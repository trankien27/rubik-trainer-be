using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using RubikTrainer.Api.Models;

namespace RubikTrainer.Api.Services;

public class JwtService(IConfiguration config)
{
    public string GenerateToken(User user)
    {
        var key = config["Jwt:Key"] ?? config["JWT_KEY"] ?? "RubikTrainerSuperSecretDevKey_ChangeInProduction_2026!";
        var issuer = config["Jwt:Issuer"] ?? config["JWT_ISSUER"] ?? "RubikTrainer";
        var audience = config["Jwt:Audience"] ?? config["JWT_AUDIENCE"] ?? "RubikTrainerClient";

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
            expires: DateTime.UtcNow.AddDays(14),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
