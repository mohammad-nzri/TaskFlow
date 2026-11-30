namespace TaskFlow.SharedKernel.Mediator;

/// <summary>
/// Represents the absence of a value for requests that return nothing.
/// </summary>
public readonly record struct Unit
{
    public static readonly Unit Value = default;
}
