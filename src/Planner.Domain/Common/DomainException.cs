namespace Planner.Domain.Common;

/// <summary>Raised when a domain invariant is violated. Application code translates it into an error result.</summary>
public class DomainException : Exception
{
    public DomainException(string message) : base(message)
    {
    }

    public DomainException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
