using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using RubikTrainer.Api.Models;

namespace RubikTrainer.Api.Services;

public class JwtService(IConfiguration config)
{
    public const int RefreshTokenLifetimeDays = 60;

    public string GenerateToken(User user)
    {
        var key = config["Jwt:Key"] ?? config["JWT_KEY"] ?? "RubikTrainerSuperSecretDevKey_ChangeInProduction_2026!";
        var issuer = config["Jwt:Issuer"] ?? config["JWT_ISSUER"] ?? "RubikTrainer";
        var audience = config["Jwt:Audience"] ?? config["JWT_AUDIENCE"] ?? "RubikTrainerClient";
        var accessMinutes = config.GetValue<int?>("Jwt:AccessTokenMinutes") ?? 120;

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim("displayName", user.DisplayName),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Role, user.Role == UserRole.Admin ? "Admin" : "User"),
            new Claim("roleId", user.Role.ToString())
        };

        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(Math.Clamp(accessMinutes, 15, 1440)),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public string GenerateRefreshToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(64);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    public string HashRefreshToken(string rawToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(bytes);
    }
}
