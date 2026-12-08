using Google.Apis.Auth;

namespace TaskFlow.Api.Services;

// Cryptographically validates a Google Identity Services ID token against Google's public keys
// and the configured Web OAuth Client ID.
public class GoogleTokenValidator : IGoogleTokenValidator
{
    private readonly string? _clientId;

    public GoogleTokenValidator(IConfiguration configuration)
    {
        _clientId = configuration["Google:ClientId"]?.Trim();
    }

    public async Task<GoogleUserInfo> ValidateAsync(string idToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_clientId))
            throw new GoogleAuthException("El inicio de sesión con Google no está configurado en el servidor.");

        GoogleJsonWebSignature.Payload payload;
        try
        {
            var settings = new GoogleJsonWebSignature.ValidationSettings
            {
                Audience = [_clientId],
            };
            payload = await GoogleJsonWebSignature.ValidateAsync(idToken, settings);
        }
        catch (InvalidJwtException ex)
        {
            throw new GoogleAuthException("El token de Google no es válido o expiró. Intenta nuevamente.", ex);
        }
        catch (Exception ex)
        {
            throw new GoogleAuthException("No se pudo verificar la cuenta con Google. Intenta de nuevo.", ex);
        }

        var email = payload.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        if (email.Length == 0 || !payload.EmailVerified)
            throw new GoogleAuthException("Tu cuenta de Google debe tener un correo verificado.");

        var displayName = string.IsNullOrWhiteSpace(payload.Name) ? email : payload.Name.Trim();
        return new GoogleUserInfo(email, displayName, payload.EmailVerified);
    }
}
