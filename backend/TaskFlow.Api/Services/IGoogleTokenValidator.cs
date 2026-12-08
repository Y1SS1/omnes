namespace TaskFlow.Api.Services;

public record GoogleUserInfo(string Email, string DisplayName, bool EmailVerified);

public interface IGoogleTokenValidator
{
    Task<GoogleUserInfo> ValidateAsync(string idToken, CancellationToken cancellationToken = default);
}

public class GoogleAuthException : Exception
{
    public GoogleAuthException(string message, Exception? innerException = null) : base(message, innerException) { }
}
