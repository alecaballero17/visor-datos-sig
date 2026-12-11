using Arquis.Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Arquis.Backend.Controllers;

[ApiController]
[Route("api/ocr")]
[Authorize]
public sealed class OcrController(LecturaMedidorOcrService ocrService) : ControllerBase
{
    public sealed class ExtraerLecturaMedidorRequest
    {
        public string? ImagenBase64 { get; set; }
        public string? MimeType { get; set; }
    }

    [HttpPost("lectura-medidor")]
    public async Task<IActionResult> ExtraerLecturaMedidor(
        [FromBody] ExtraerLecturaMedidorRequest? request,
        CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.ImagenBase64))
        {
            return BadRequest(new { error = "Debe adjuntar una fotografía en Base64 para analizar la lectura." });
        }

        try
        {
            var resultado = await ocrService.ExtraerLecturaAsync(
                request.ImagenBase64,
                request.MimeType,
                cancellationToken);

            return Ok(new
            {
                detectada = resultado.Detectada,
                lectura = resultado.Lectura,
                textoDetectado = resultado.TextoDetectado,
                confianza = resultado.Confianza,
                observacion = resultado.Observacion
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (OcrConfiguracionException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = ex.Message });
        }
        catch (OcrProveedorException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
        }
    }
}
