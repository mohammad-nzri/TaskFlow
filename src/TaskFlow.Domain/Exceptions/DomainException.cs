namespace TaskFlow.Domain.Exceptions;

/// <summary>
/// A business rule was broken. <see cref="Code"/> is a stable, machine-readable identifier that
/// clients can switch on; the message is for humans.
/// </summary>
public class DomainException : Exception
{
    public DomainException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed class NotFoundException : DomainException
{
    public NotFoundException(string entity, object id)
        : base("not_found", $"{entity} '{id}' was not found.")
    {
    }
}

public sealed class ForbiddenException : DomainException
{
    public ForbiddenException(string message = "You do not have permission to perform this action.")
        : base("forbidden", message)
    {
    }
}

public class ConflictException : DomainException
{
    public ConflictException(string code, string message)
        : base(code, message)
    {
    }
}

/// <summary>
/// The caller edited a stale copy of a row: the version it sent no longer matches the stored one.
/// </summary>
public sealed class ConcurrencyConflictException : ConflictException
{
    public ConcurrencyConflictException(string entity)
        : base("concurrency_conflict", $"The {entity} was changed by someone else. Reload it and try again.")
    {
    }
}

public sealed class AuthenticationFailedException : DomainException
{
    public AuthenticationFailedException(string code, string message)
        : base(code, message)
    {
    }
}
