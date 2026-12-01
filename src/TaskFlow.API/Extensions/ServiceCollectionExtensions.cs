using System.Reflection;
using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using StackExchange.Redis;
using TaskFlow.API.Hubs;
using TaskFlow.API.Security;
using TaskFlow.Application.Abstractions;
using TaskFlow.Infrastructure.Caching;
using TaskFlow.Infrastructure.Identity;
using TaskFlow.Infrastructure.Jobs;

namespace TaskFlow.API.Extensions;

public static class ServiceCollectionExtensions
{
    public const string ApiRateLimitPolicy = "api";
    public const string CorsPolicy = "clients";

    public static IServiceCollection AddApiControllers(this IServiceCollection services)
    {
        services
            .AddControllers()
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
                options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
            });

        services.Configure<ApiBehaviorOptions>(options =>
        {
            // Model binding errors (malformed JSON, wrong types) use the same problem shape as FluentValidation errors.
            options.InvalidModelStateResponseFactory = context =>
            {
                var errors = context.ModelState
                    .Where(e => e.Value?.Errors.Count > 0)
                    .ToDictionary(
                        e => e.Key,
                        e => e.Value!.Errors.Select(x => string.IsNullOrEmpty(x.ErrorMessage) ? "The value is invalid." : x.ErrorMessage).ToArray());

                return new BadRequestObjectResult(ProblemResponses.CreateValidation(context.HttpContext, errors))
                {
                    ContentTypes = { "application/problem+json" }
                };
            };
        });

        services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = context =>
            {
                context.ProblemDetails.Extensions.TryAdd("traceId", context.HttpContext.TraceIdentifier);
            };
        });

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        return services;
    }

    public static IServiceCollection AddJwtAuthentication(this IServiceCollection services)
    {
        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>, IOptions<HangfireOptions>>((options, jwtOptions, hangfire) =>
            {
                var jwt = jwtOptions.Value;
                var dashboardPath = hangfire.Value.DashboardPath;

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwt.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = JwtTokenService.CreateSigningKey(jwt.SigningKey),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30)
                };

                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        var request = context.HttpContext.Request;

                        // Browsers cannot set headers on WebSocket requests, so SignalR sends the token in the query string.
                        if (request.Path.StartsWithSegments("/hubs") && request.Query.TryGetValue("access_token", out var queryToken))
                            context.Token = queryToken;
                        else if (DashboardCookie.AppliesTo(request, dashboardPath) && request.Cookies.TryGetValue(DashboardCookie.Name, out var cookieToken))
                            context.Token = cookieToken;

                        return Task.CompletedTask;
                    },
                    OnTokenValidated = async context =>
                    {
                        // Re-checked on every request: disabled accounts, password changes and "sign out
                        // everywhere" invalidate access tokens immediately, not when they expire.
                        var principal = context.Principal!;
                        var validator = context.HttpContext.RequestServices.GetRequiredService<SecurityStampValidator>();
                        var valid = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
                            && await validator.IsValidAsync(userId, principal.FindFirstValue(JwtTokenService.SecurityStampClaim),
                                principal.IsInRole(JwtTokenService.SystemAdminRole), context.HttpContext.RequestAborted);

                        if (!valid)
                            context.Fail("The session is no longer valid.");
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        if (context.Response.HasStarted)
                            return;

                        var detail = context.AuthenticateFailure switch
                        {
                            SecurityTokenExpiredException => "The access token has expired.",
                            not null when context.AuthenticateFailure.Message.Contains("no longer valid", StringComparison.Ordinal) =>
                                "The session is no longer valid. Sign in again.",
                            _ => "A valid bearer token is required."
                        };

                        await ProblemResponses.WriteAsync(context.HttpContext,
                            ProblemResponses.Create(context.HttpContext, StatusCodes.Status401Unauthorized, detail, "unauthorized"));
                    },
                    OnForbidden = context => ProblemResponses.WriteAsync(context.HttpContext,
                        ProblemResponses.Create(context.HttpContext, StatusCodes.Status403Forbidden,
                            "You do not have permission to perform this action.", "forbidden"))
                };
            });

        services.AddAuthorization();
        services.AddScoped<IAuthorizationHandler, WorkspacePermissionHandler>();
        services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, WorkspaceAuthorizationResultHandler>();
        return services;
    }

    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);

                return new ValueTask(ProblemResponses.WriteAsync(context.HttpContext,
                    ProblemResponses.Create(context.HttpContext, StatusCodes.Status429TooManyRequests,
                        "Too many requests. Please wait a moment and try again.", "rate_limited")));
            };

            // Sign-in endpoints: a small fixed window per IP address against password guessing. It is a
            // global limiter, so it applies on top of the per-user policy that every controller gets.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                if (!IsSignInRequest(context.Request))
                    return RateLimitPartition.GetNoLimiter(string.Empty);

                var permitLimit = context.RequestServices.GetRequiredService<IConfiguration>().GetValue("RateLimiting:AuthPermitLimit", 20);
                return RateLimitPartition.GetFixedWindowLimiter(
                    $"auth:{context.Connection.RemoteIpAddress}",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
            });

            // Everything else: a token bucket per signed-in user (or per IP for anonymous calls).
            options.AddPolicy(ApiRateLimitPolicy, context =>
            {
                var config = context.RequestServices.GetRequiredService<IConfiguration>();
                var user = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
                var key = user is not null ? $"user:{user}" : $"ip:{context.Connection.RemoteIpAddress}";
                var tokens = config.GetValue("RateLimiting:ApiTokensPerMinute", 300);

                return RateLimitPartition.GetTokenBucketLimiter(key, _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = tokens,
                    TokensPerPeriod = tokens,
                    ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            });
        });

        return services;
    }

    private static bool IsSignInRequest(HttpRequest request) =>
        HttpMethods.IsPost(request.Method)
        && (request.Path.StartsWithSegments("/api/auth/login")
            || request.Path.StartsWithSegments("/api/auth/register")
            || request.Path.StartsWithSegments("/api/auth/refresh"));

    public static IServiceCollection AddRealtime(this IServiceCollection services, IConfiguration configuration)
    {
        var signalR = services.AddSignalR(options =>
        {
            options.MaximumReceiveMessageSize = 32 * 1024;
            options.EnableDetailedErrors = false;
            options.AddFilter<SessionValidationHubFilter>();
        }).AddJsonProtocol(options =>
        {
            // Same wire format as the REST API: enums travel as their names.
            options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });

        // With Redis configured, the backplane lets an event raised on one instance reach clients on every instance.
        if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString("Redis")))
        {
            signalR.AddStackExchangeRedis(options =>
            {
                var redisOptions = configuration.GetSection(RedisOptions.SectionName).Get<RedisOptions>() ?? new RedisOptions();
                options.Configuration = redisOptions.Configure(ConfigurationOptions.Parse(configuration.GetConnectionString("Redis")!));
                options.Configuration.ChannelPrefix = RedisChannel.Literal(configuration.GetValue("Redis:InstanceName", "taskflow:") + "signalr");
            });
        }

        services.AddSingleton<HubConnectionRegistry>();
        services.AddSingleton<HubSessionGuard>();
        services.AddSingleton<SessionValidationHubFilter>();
        services.AddHostedService<HubSessionSweeper>();
        services.AddSingleton<IRealtimeNotifier, SignalRRealtimeNotifier>();
        return services;
    }

    public static IServiceCollection AddClientCors(this IServiceCollection services, IConfiguration configuration)
    {
        var origins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        services.AddCors(options => options.AddPolicy(CorsPolicy, policy =>
        {
            if (origins.Length > 0)
                policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials().WithExposedHeaders("Idempotent-Replayed", "X-Correlation-Id");
        }));
        return services;
    }

    public static IServiceCollection AddSwaggerDocumentation(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "TaskFlow API",
                Version = "v1",
                Description = "Multi-tenant task and project management: workspaces, teams, projects, kanban boards, "
                    + "tasks, comments, activity, notifications and audit logs. Sign in with POST /api/auth/login, "
                    + "then click Authorize and paste the access token.",
                License = new OpenApiLicense { Name = "MIT", Url = new Uri("https://opensource.org/licenses/MIT") }
            });

            var bearer = new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Description = "JWT access token. Paste the token only; the 'Bearer ' prefix is added for you.",
                In = ParameterLocation.Header,
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            };

            options.AddSecurityDefinition("Bearer", bearer);
            options.AddSecurityRequirement(new OpenApiSecurityRequirement { [bearer] = [] });

            options.DocInclusionPredicate((_, api) => api.RelativePath?.StartsWith("api/", StringComparison.OrdinalIgnoreCase) == true);
            options.SupportNonNullableReferenceTypes();
            options.CustomSchemaIds(type => type.FullName!.Replace("TaskFlow.Application.Features.", string.Empty, StringComparison.Ordinal).Replace('+', '.'));

            foreach (var assembly in new[] { Assembly.GetExecutingAssembly(), typeof(Application.ApplicationStartup).Assembly })
            {
                var xml = Path.Combine(AppContext.BaseDirectory, $"{assembly.GetName().Name}.xml");
                if (File.Exists(xml))
                    options.IncludeXmlComments(xml, includeControllerXmlComments: true);
            }
        });

        return services;
    }
}
