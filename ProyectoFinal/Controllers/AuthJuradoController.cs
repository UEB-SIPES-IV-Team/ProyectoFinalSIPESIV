using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using ProyectoFinal.Negocio.DTOs;
using ProyectoFinal.Negocio.Services;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace ProyectoFinal.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AuthJuradoController : ControllerBase
    {
        private readonly AuthService _authService;
        private readonly IConfiguration _configuration;

        public AuthJuradoController(
            AuthService authService,
            IConfiguration configuration)
        {
            _authService = authService;
            _configuration = configuration;
        }

        [HttpPost("Login")]
        public async Task<IActionResult> Login([FromBody] LoginRequestDto request)
        {
            try
            {
                var usuario = await _authService.ValidarCredenciales(
                    request.Username,
                    request.Password
                );

                if (usuario == null)
                {
                    return Unauthorized(new
                    {
                        message = "Usuario o contraseña incorrectos."
                    });
                }

                // Consultar el rol real y el lJurado_id asociado a lPersona_id
                string connectionString = _configuration.GetConnectionString("DefaultConnection")
                    ?? throw new InvalidOperationException("Falta configurar la cadena de conexión DefaultConnection.");

                int juradoId = 0;
                string rolNombre = string.Empty;

                await using (var conn = new NpgsqlConnection(connectionString))
                {
                    await conn.OpenAsync();
                    const string sql = @"
                        SELECT r.""sRol_nm"", COALESCE(j.""lJurado_id"", 0)
                        FROM public.""tblUsuario"" u
                        INNER JOIN public.""tblRol"" r ON r.""lRol_id"" = u.""lRol_id""
                        LEFT JOIN public.""tblJurado"" j ON j.""lPersona_id"" = u.""lPersona_id""
                        WHERE u.""lUsuario_id"" = @usuarioId
                        LIMIT 1;";

                    await using var cmd = new NpgsqlCommand(sql, conn);
                    cmd.Parameters.AddWithValue("usuarioId", usuario.lUsuario_id);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        rolNombre = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                        juradoId = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                    }
                }

                if (!string.Equals(rolNombre.Trim(), "Jurado", StringComparison.OrdinalIgnoreCase) || juradoId <= 0)
                {
                    return StatusCode(403, new
                    {
                        message = "Tu cuenta no tiene el rol Jurado o no está vinculada a un jurado activo."
                    });
                }

                var claims = new List<Claim>
                {
                    new Claim(ClaimTypes.NameIdentifier, usuario.lUsuario_id.ToString()),
                    new Claim(ClaimTypes.Name, usuario.sUsername),
                    new Claim(ClaimTypes.Role, "Jurado"),
                    new Claim("PersonaId", usuario.lPersona_id.ToString()),
                    new Claim("JuradoId", juradoId.ToString())
                };

                var jwtKey = _configuration["Jwt:Key"]
                    ?? throw new InvalidOperationException("Falta configurar Jwt:Key en appsettings.json.");

                var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
                var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);
                var expiration = DateTime.UtcNow.AddHours(8);

                var token = new JwtSecurityToken(
                    issuer: _configuration["Jwt:Issuer"],
                    audience: _configuration["Jwt:Audience"],
                    claims: claims,
                    expires: expiration,
                    signingCredentials: credentials
                );

                var tokenString = new JwtSecurityTokenHandler().WriteToken(token);

                return Ok(new
                {
                    token = tokenString,
                    expiresAt = expiration,
                    usuario = new
                    {
                        id = usuario.lUsuario_id,
                        personaId = usuario.lPersona_id,
                        juradoId = juradoId,
                        username = usuario.sUsername,
                        rol = "Jurado"
                    }
                });
            }
            catch (Exception ex)
            {
                string detalleError = ex.InnerException != null
                    ? $"{ex.Message} -> {ex.InnerException.Message}"
                    : ex.Message;

                return StatusCode(500, new
                {
                    message = $"Error en backend: {detalleError}"
                });
            }
        }
    }
}