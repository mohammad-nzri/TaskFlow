using Microsoft.Extensions.DependencyInjection;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.UnitTests.SharedKernel;

public class MediatorTests
{
    public sealed record Ping(string Message) : IRequest<string>;

    public sealed record Unhandled : IRequest<int>;

    public sealed record SomethingHappened : INotification;

    public sealed record SomethingBroke : INotification;

    public sealed class PingHandler : IRequestHandler<Ping, string>
    {
        public Task<string> Handle(Ping request, CancellationToken cancellationToken) => Task.FromResult($"pong: {request.Message}");
    }

    public sealed class Recorder
    {
        public List<string> Calls { get; } = [];
    }

    public sealed class FirstListener(Recorder recorder) : INotificationHandler<SomethingHappened>
    {
        public Task Handle(SomethingHappened notification, CancellationToken cancellationToken)
        {
            recorder.Calls.Add("first");
            return Task.CompletedTask;
        }
    }

    public sealed class FailingListener : INotificationHandler<SomethingBroke>
    {
        public Task Handle(SomethingBroke notification, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("cache is down");
    }

    public sealed class SurvivingListener(Recorder recorder) : INotificationHandler<SomethingBroke>
    {
        public Task Handle(SomethingBroke notification, CancellationToken cancellationToken)
        {
            recorder.Calls.Add("survivor");
            return Task.CompletedTask;
        }
    }

    public sealed class SecondListener(Recorder recorder) : INotificationHandler<SomethingHappened>
    {
        public Task Handle(SomethingHappened notification, CancellationToken cancellationToken)
        {
            recorder.Calls.Add("second");
            return Task.CompletedTask;
        }
    }

    public sealed class OuterBehavior<TRequest, TResponse>(Recorder recorder) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : IRequest<TResponse>
    {
        public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            recorder.Calls.Add("outer:before");
            var response = await next();
            recorder.Calls.Add("outer:after");
            return response;
        }
    }

    public sealed class InnerBehavior<TRequest, TResponse>(Recorder recorder) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : IRequest<TResponse>
    {
        public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            recorder.Calls.Add("inner:before");
            var response = await next();
            recorder.Calls.Add("inner:after");
            return response;
        }
    }

    private static ServiceProvider BuildProvider(bool withBehaviors = false)
    {
        var services = new ServiceCollection();
        services.AddSingleton<Recorder>();
        services.AddMediator(typeof(MediatorTests).Assembly);
        if (withBehaviors)
        {
            services.AddScoped(typeof(IPipelineBehavior<,>), typeof(OuterBehavior<,>));
            services.AddScoped(typeof(IPipelineBehavior<,>), typeof(InnerBehavior<,>));
        }
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Send_routes_to_the_registered_handler()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        (await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new Ping("hi"))).Should().Be("pong: hi");
    }

    [Fact]
    public async Task Behaviors_wrap_the_handler_in_registration_order()
    {
        using var provider = BuildProvider(withBehaviors: true);
        using var scope = provider.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new Ping("hi"));

        provider.GetRequiredService<Recorder>().Calls.Should().Equal("outer:before", "inner:before", "inner:after", "outer:after");
    }

    [Fact]
    public async Task Publish_reaches_every_handler()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IMediator>().Publish(new SomethingHappened());

        provider.GetRequiredService<Recorder>().Calls.Should().BeEquivalentTo("first", "second");
    }

    [Fact]
    public async Task PublishEvent_dispatches_on_the_runtime_type()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        INotification notification = new SomethingHappened();

        await scope.ServiceProvider.GetRequiredService<IMediator>().PublishEvent(notification);

        provider.GetRequiredService<Recorder>().Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_failing_event_handler_does_not_fail_the_publisher_or_stop_the_others()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        await mediator.Publish(new SomethingBroke());
        await mediator.PublishEvent(new SomethingBroke());

        provider.GetRequiredService<Recorder>().Calls.Should().Equal("survivor", "survivor");
    }

    [Fact]
    public async Task Send_without_a_handler_throws()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        var act = () => scope.ServiceProvider.GetRequiredService<IMediator>().Send(new Unhandled());

        await act.Should().ThrowAsync<HandlerNotFoundException>();
    }
}
