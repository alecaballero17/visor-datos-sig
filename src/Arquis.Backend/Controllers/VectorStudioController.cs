using System.Text;
using Arquis.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace Arquis.Backend.Controllers;

[ApiController]
[Route("api/vector-studio")]
public sealed class VectorStudioController(VectorStudioService studio, GeoDataService geo) : ControllerBase
{
    [HttpGet("resumen")]
    public async Task<IActionResult> GetResumen(CancellationToken ct) =>
        Ok(await studio.ObtenerResumenAsync(ct));

    [HttpPost("preview-codes")]
    public async Task<IActionResult> PreviewCodes([FromBody] VectorStudioService.PreviewCodesRequest req, CancellationToken ct)
    {
        try
        {
            return Ok(await studio.PreviewCodesAsync(req, ct));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("features")]
    public async Task<IActionResult> CreateFeature([FromBody] VectorStudioService.CreateVectorRequest req, CancellationToken ct)
    {
        try
        {
            var result = await studio.CreateFeatureAsync(req, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPut("features/{layer}/{id:int}")]
    public async Task<IActionResult> UpdateFeature(string layer, int id, [FromBody] VectorStudioService.UpdateVectorRequest req, CancellationToken ct)
    {
        try
        {
            var result = await studio.UpdateFeatureAsync(layer, id, req, ct);
            return result is null ? NotFound(new { error = "No se encontró el vector solicitado." }) : Ok(result);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("features/{layer}/{id:int}")]
    public async Task<IActionResult> DeleteFeature(string layer, int id, CancellationToken ct)
    {
        try
        {
            var ok = await studio.DeleteFeatureAsync(layer, id, ct);
            return ok ? Ok(new { success = true, layer, id }) : NotFound(new { error = "No se encontró el vector a eliminar." });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("delete-bbox")]
    public async Task<IActionResult> DeleteInBbox([FromBody] VectorStudioService.DeleteBboxRequest req, CancellationToken ct)
    {
        try
        {
            return Ok(await studio.DeleteInBboxAsync(req, ct));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("manzanas/{idManzana:int}/subdividir")]
    public async Task<IActionResult> SubdividirManzana(int idManzana, [FromBody] VectorStudioService.SubdividirManzanaRequest req, CancellationToken ct)
    {
        try
        {
            return Ok(await studio.SubdividirManzanaAsync(idManzana, req, ct));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("vincular")]
    public async Task<IActionResult> VincularEspacial(CancellationToken ct)
    {
        try
        {
            return Ok(await studio.VincularRelacionesEspacialesAsync(ct));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet("export/sql")]
    public async Task<IActionResult> ExportSql([FromQuery] bool soloGenerados = true, CancellationToken ct = default)
    {
        var sqlText = await studio.GenerarSqlMigracionAsync(soloGenerados, ct);
        var bytes = Encoding.UTF8.GetBytes(sqlText);
        return File(bytes, "application/sql; charset=utf-8", $"capas-sig-produccion-{DateTime.Now:yyyyMMdd-HHmm}.sql");
    }

    [HttpGet("export/geojson/{layer}")]
    public async Task<IActionResult> ExportGeoJson(string layer, [FromQuery] int limit = 5000, CancellationToken ct = default)
    {
        try
        {
            var norm = VectorStudioService.NormalizeLayerKey(layer);
            var gj = await geo.GetGeoJsonAsync(norm, null, null, limit, ct);
            return Ok(gj);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Capa no válida." });
        }
    }
}
