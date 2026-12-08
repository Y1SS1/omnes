using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using TaskFlow.Api.Controllers;
using TaskFlow.Api.Dtos;
using TaskFlow.Api.Services;
using Xunit;

namespace TaskFlow.Api.Tests;

public class AuthControllerTests
{
    private sealed class FakeGoogleValidator : IGoogleTokenValidator
    {
        public Func<string, GoogleUserInfo> Handler { get; set; } =
            _ => new GoogleUserInfo("persona@gmail.com", "Persona Prueba", true);

        public Task<GoogleUserInfo> ValidateAsync(string idToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(Handler(idToken));
    }

    private static AuthController NewController(
        out Data.AppDbContext db,
        IGoogleTokenValidator? googleValidator = null,
        bool allowPasswordLogin = true,
        string? googleClientId = "test-client-id.apps.googleusercontent.com")
    {
        db = TestHelpers.NewDbContext();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Google:ClientId"] = googleClientId,
                ["Auth:AllowPasswordLogin"] = allowPasswordLogin.ToString(),
            })
            .Build();
        return new AuthController(db, TestHelpers.NewJwtService(), googleValidator, config);
    }

    [Fact]
    public async Task Register_WithNewEmail_CreatesUserAndReturnsToken()
    {
        var controller = NewController(out var db);

        var result = await controller.Register(new RegisterRequest("ana@example.com", "Secret123!", "Ana"));

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var body = Assert.IsType<AuthResponse>(ok.Value);
        Assert.Equal("ana@example.com", body.Email);
        Assert.False(string.IsNullOrWhiteSpace(body.Token));
        Assert.Equal(1, db.Users.Count());
    }

    [Fact]
    public async Task Register_WithDuplicateEmail_ReturnsConflict()
    {
        var controller = NewController(out _);
        await controller.Register(new RegisterRequest("ana@example.com", "Secret123!", "Ana"));

        var result = await controller.Register(new RegisterRequest("ANA@example.com", "Other123!", "Ana 2"));

        Assert.IsType<ConflictObjectResult>(result.Result);
    }

    [Fact]
    public async Task Register_WithoutPassword_ReturnsBadRequest()
    {
        var controller = NewController(out _);

        var result = await controller.Register(new RegisterRequest("ana@example.com", "", "Ana"));

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task RegisterWorker_GeneratesCompanyEmailFromNames()
    {
        var controller = NewController(out _);

        var result = await controller.RegisterWorker(new RegisterWorkerRequest("Carlos", "Soto", "Secret123!"));

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var body = Assert.IsType<AuthResponse>(ok.Value);
        Assert.Equal("csoto@omnes.cl", body.Email);
        Assert.Equal("Trabajador", body.Role);
    }

    [Fact]
    public async Task RegisterWorker_WithRepeatedName_AppendsSuffixToEmail()
    {
        var controller = NewController(out _);
        await controller.RegisterWorker(new RegisterWorkerRequest("Carlos", "Soto", "Secret123!"));

        var result = await controller.RegisterWorker(new RegisterWorkerRequest("Carlos", "Soto", "Secret123!"));

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var body = Assert.IsType<AuthResponse>(ok.Value);
        Assert.Equal("csoto2@omnes.cl", body.Email);
    }

    [Fact]
    public async Task Login_WithCorrectCredentials_ReturnsToken()
    {
        var controller = NewController(out _);
        await controller.Register(new RegisterRequest("ana@example.com", "Secret123!", "Ana"));

        var result = await controller.Login(new LoginRequest("ana@example.com", "Secret123!"));

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.IsType<AuthResponse>(ok.Value);
    }

    [Fact]
    public async Task Login_WithWrongPassword_ReturnsUnauthorized()
    {
        var controller = NewController(out _);
        await controller.Register(new RegisterRequest("ana@example.com", "Secret123!", "Ana"));

        var result = await controller.Login(new LoginRequest("ana@example.com", "wrong-password"));

        Assert.IsType<UnauthorizedObjectResult>(result.Result);
    }

    [Fact]
    public async Task Login_WithUnknownEmail_ReturnsUnauthorized()
    {
        var controller = NewController(out _);

        var result = await controller.Login(new LoginRequest("nadie@example.com", "whatever"));

        Assert.IsType<UnauthorizedObjectResult>(result.Result);
    }

    [Fact]
    public async Task GoogleLogin_WithNewUser_CreatesAccountWithGoogleNameAndAssignsAdminForAdminEmail()
    {
        var validator = new FakeGoogleValidator
        {
            Handler = _ => new GoogleUserInfo(AppConstants.AdminEmail, "Victor Yissi", true),
        };
        var controller = NewController(out var db, validator, allowPasswordLogin: false);

        var result = await controller.GoogleLogin(new GoogleLoginRequest("valid-google-token"));

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var body = Assert.IsType<AuthResponse>(ok.Value);
        Assert.Equal(AppConstants.AdminEmail, body.Email);
        Assert.Equal("Victor Yissi", body.DisplayName);
        Assert.Equal("Admin", body.Role);
        Assert.False(string.IsNullOrWhiteSpace(body.Token));
        Assert.Equal(1, db.Users.Count());
    }

    [Fact]
    public async Task GoogleLogin_WithInvalidToken_ReturnsUnauthorized()
    {
        var validator = new FakeGoogleValidator
        {
            Handler = _ => throw new GoogleAuthException("Token inválido."),
        };
        var controller = NewController(out _, validator, allowPasswordLogin: false);

        var result = await controller.GoogleLogin(new GoogleLoginRequest("bad-token"));

        Assert.IsType<UnauthorizedObjectResult>(result.Result);
    }

    [Fact]
    public async Task PasswordEndpoints_ReturnForbidden_WhenAllowPasswordLoginIsFalse()
    {
        var controller = NewController(out _, new FakeGoogleValidator(), allowPasswordLogin: false);

        var reg = Assert.IsType<ObjectResult>((await controller.Register(new RegisterRequest("a@b.cl", "Pass123!", "A"))).Result);
        var worker = Assert.IsType<ObjectResult>((await controller.RegisterWorker(new RegisterWorkerRequest("Ana", "Paz", "Pass123!"))).Result);
        var login = Assert.IsType<ObjectResult>((await controller.Login(new LoginRequest("a@b.cl", "Pass123!"))).Result);

        Assert.Equal(StatusCodes.Status403Forbidden, reg.StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, worker.StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, login.StatusCode);
    }
}
