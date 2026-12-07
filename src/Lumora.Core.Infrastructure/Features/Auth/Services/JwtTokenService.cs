using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

using Lumora.Core.Application.Services;
using Lumora.Core.Application.Configurations;
using Lumora.Core.Application.Common.Constants;

namespace Lumora.Core.Infrastructure.Services;

public class JwtTokenService : IJwtTokenService
{
    private readonly JwtOptions _jwtOptions;

    public JwtTokenService(IOptions<JwtOptions> jwtOptions)
    {
        _jwtOptions = jwtOptions.Value;
    }

    public string GenerateRefreshToken()
    {
        var randomBytes = RandomNumberGenerator.GetBytes(64);
        return Convert.ToBase64String(randomBytes);
    }

    public string GenerateToken(
      Guid userId,
      string email,
      IReadOnlyCollection<string> permissions,
      Guid? tenantId = null,
      Guid? deviceSessionId = null)
    {
        var claims = new List<Claim>
    {
      new(JwtRegisteredClaimNames.Sub, userId.ToString()),
      new(JwtRegisteredClaimNames.Email, email),
      new(ClaimTypes.Role, "USER"),
      new(ClaimTypes.NameIdentifier, userId.ToString())
    };

        claims.AddRange(
          permissions.Select(permission => new Claim(ClaimNames.Permission, permission)));

        if (tenantId.HasValue)
        {
            claims.Add(new Claim(ClaimNames.TenantId, tenantId.Value.ToString()));
        }

        if (deviceSessionId.HasValue)
            claims.Add(new Claim(ClaimNames.DeviceSessionId, deviceSessionId.Value.ToString()));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtOptions.Key));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _jwtOptions.Issuer,
            audience: _jwtOptions.Audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(_jwtOptions.ExpireMinutes),
            signingCredentials: creds
          );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}