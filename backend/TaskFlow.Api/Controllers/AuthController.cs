using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Dtos;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private const string WorkerEmailDomain = "omnes.cl";
    private const string PasswordDisabledMessage = "El inicio de sesión con contraseña está deshabilitado. Ingresa con tu cuenta de Google.";

    private readonly AppDbContext _db;
    private readonly JwtTokenService _jwt;
    private readonly IGoogleTokenValidator? _googleValidator;
    private readonly string? _googleClientId;
    private readonly bool _allowPasswordLogin;

    public AuthController(
        AppDbContext db,
        JwtTokenService jwt,
        IGoogleTokenValidator? googleValidator = null,
        IConfiguration? configuration = null)
    {
        _db = db;
        _jwt = jwt;
        _googleValidator = googleValidator;
        _googleClientId = configuration?["Google:ClientId"]?.Trim();
        // Default to true when no configuration is injected (keeps existing unit tests simple),
        // while appsettings.json explicitly sets Auth:AllowPasswordLogin = false in production.
        _allowPasswordLogin = configuration?.GetValue<bool?>("Auth:AllowPasswordLogin") ?? true;
    }

    [HttpGet("config")]
    public ActionResult<AuthConfigResponse> GetConfig() =>
        Ok(new AuthConfigResponse(
            string.IsNullOrWhiteSpace(_googleClientId) ? null : _googleClientId,
            _allowPasswordLogin));

    [HttpPost("google")]
    public async Task<ActionResult<AuthResponse>> GoogleLogin(
        GoogleLoginRequest req, CancellationToken cancellationToken = default)
    {
        var idToken = req.IdToken?.Trim() ?? string.Empty;
        if (idToken.Length == 0)
            return BadRequest("Falta el token de Google.");
        if (_googleValidator is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                "El inicio de sesión con Google no está configurado en el servidor.");

        GoogleUserInfo googleUser;
        try
        {
            googleUser = await _googleValidator.ValidateAsync(idToken, cancellationToken);
        }
        catch (GoogleAuthException ex)
        {
            return Unauthorized(ex.Message);
        }

        var email = googleUser.Email.Trim().ToLowerInvariant();
        var displayName = string.IsNullOrWhiteSpace(googleUser.DisplayName) ? email : googleUser.DisplayName.Trim();
        var isAdminEmail = email == AppConstants.AdminEmail;

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email, cancellationToken);
        if (user is null)
        {
            user = new User
            {
                Email = email,
                PasswordHash = string.Empty,
                DisplayName = displayName,
                Role = isAdminEmail ? UserRole.Admin : UserRole.Trabajador,
            };
            _db.Users.Add(user);
            await _db.SaveChangesAsync(cancellationToken);
        }
        else
        {
            var changed = false;
            if (!string.Equals(user.DisplayName, displayName, StringComparison.Ordinal))
            {
                user.DisplayName = displayName;
                changed = true;
            }
            if (isAdminEmail && user.Role != UserRole.Admin)
            {
                user.Role = UserRole.Admin;
                changed = true;
            }
            if (changed) await _db.SaveChangesAsync(cancellationToken);
        }

        var token = _jwt.GenerateToken(user);
        return Ok(new AuthResponse(token, user.Id, user.Email, user.DisplayName, user.Role.ToString(), user.JobTitle));
    }

    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest req)
    {
        if (!_allowPasswordLogin)
            return StatusCode(StatusCodes.Status403Forbidden, PasswordDisabledMessage);

        if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Password))
            return BadRequest("Email y contraseña son obligatorios.");

        var email = req.Email.Trim().ToLowerInvariant();
        if (await _db.Users.AnyAsync(u => u.Email == email))
            return Conflict("Ya existe una cuenta con ese correo.");

        var user = new User
        {
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password),
            DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? req.Email : req.DisplayName,
            Role = email == AppConstants.AdminEmail ? UserRole.Admin : UserRole.Trabajador
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();

        var token = _jwt.GenerateToken(user);
        return Ok(new AuthResponse(token, user.Id, user.Email, user.DisplayName, user.Role.ToString(), user.JobTitle));
    }

    [HttpPost("register-worker")]
    public async Task<ActionResult<AuthResponse>> RegisterWorker(RegisterWorkerRequest req)
    {
        if (!_allowPasswordLogin)
            return StatusCode(StatusCodes.Status403Forbidden, PasswordDisabledMessage);

        if (string.IsNullOrWhiteSpace(req.FirstName) || string.IsNullOrWhiteSpace(req.LastName) || string.IsNullOrWhiteSpace(req.Password))
            return BadRequest("Nombre, apellido y contraseña son obligatorios.");

        var localPart = Slugify(req.FirstName).FirstOrDefault() + Slugify(req.LastName);
        if (string.IsNullOrEmpty(localPart))
            return BadRequest("Nombre o apellido inválido.");

        var email = $"{localPart}@{WorkerEmailDomain}";
        var suffix = 2;
        while (await _db.Users.AnyAsync(u => u.Email == email))
        {
            email = $"{localPart}{suffix}@{WorkerEmailDomain}";
            suffix++;
        }

        var user = new User
        {
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password),
            DisplayName = $"{req.FirstName.Trim()} {req.LastName.Trim()}",
            Role = UserRole.Trabajador
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();

        var token = _jwt.GenerateToken(user);
        return Ok(new AuthResponse(token, user.Id, user.Email, user.DisplayName, user.Role.ToString(), user.JobTitle));
    }

    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req)
    {
        if (!_allowPasswordLogin)
            return StatusCode(StatusCodes.Status403Forbidden, PasswordDisabledMessage);

        var email = req.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (user is null || string.IsNullOrEmpty(user.PasswordHash) || !BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash))
            return Unauthorized("Credenciales inválidas.");

        var token = _jwt.GenerateToken(user);
        return Ok(new AuthResponse(token, user.Id, user.Email, user.DisplayName, user.Role.ToString(), user.JobTitle));
    }

    private static string Slugify(string input)
    {
        var normalized = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsLetter(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}
