using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Arquis.Backend.Data;
using Arquis.Backend.Hubs;
using Arquis.Backend.Models.Entities;
using Arquis.Backend.Services;

namespace Arquis.Backend.Controllers
{
    [ApiController]
    [Route("api/rutas-trabajo")]
    public class RutasTrabajoController : ControllerBase
    {
        private readonly ArquisDbContext _context;
        private readonly IHubContext<TrackingHub> _hubContext;
        private readonly DijkstraRoutingService _routingService;

        public RutasTrabajoController(
            ArquisDbContext context,
            IHubContext<TrackingHub> hubContext,
            DijkstraRoutingService routingService)
        {
            _context = context;
            _hubContext = hubContext;
            _routingService = routingService;
        }

        [HttpGet]
        public async Task<IActionResult> Listar([FromQuery] string? estado, [FromQuery] string? operario)
        {
            var query = _context.RutasTrabajo.Include(r => r.Puntos).AsQueryable();

            if (!string.IsNullOrWhiteSpace(estado))
                query = query.Where(r => r.Estado == estado);

            if (!string.IsNullOrWhiteSpace(operario))
                query = query.Where(r => r.OperarioAsignado == operario || r.OperarioId == operario);

            var rutasLista = await query
                .OrderByDescending(r => r.FechaCreacion)
                .ToListAsync();

            await CompletarTitularesFaltantesAsync(rutasLista.SelectMany(r => r.Puntos));

            var rutas = rutasLista
                .Select(r => new
                {
                    r.Id,
                    r.Codigo,
                    r.Titulo,
                    r.Tipo,
                    r.Estado,
                    r.Prioridad,
                    r.OperarioAsignado,
                    r.OperarioId,
                    r.CreadoPor,
                    r.FechaCreacion,
                    r.FechaAsignacion,
                    r.FechaCompletado,
                    r.Observaciones,
                    r.PartidaLatitud,
                    r.PartidaLongitud,
                    r.PartidaNombre,
                    r.DistanciaTotalMetros,
                    r.TiempoEstimadoMinutos,
                    r.GeometriaRutaGeoJson,
                    TotalPuntos = r.Puntos.Count,
                    PuntosCompletados = r.Puntos.Count(p => p.Estado == "Completado" || p.Estado == "Ejecutado"),
                    Puntos = r.Puntos.OrderBy(p => p.Orden).ToList()
                })
                .ToList();

            return Ok(rutas);
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> ObtenerPorId(int id)
        {
            var ruta = await _context.RutasTrabajo
                .Include(r => r.Puntos.OrderBy(p => p.Orden))
                .FirstOrDefaultAsync(r => r.Id == id);

            if (ruta == null) return NotFound(new { error = "Ruta de trabajo no encontrada." });

            await CompletarTitularesFaltantesAsync(ruta.Puntos);
            return Ok(ruta);
        }

        [HttpGet("asignadas")]
        public async Task<IActionResult> ObtenerAsignadas([FromQuery] string? operario)
        {
            var op = !string.IsNullOrWhiteSpace(operario)
                ? operario.Trim()
                : (User.Identity?.IsAuthenticated == true ? User.Identity.Name! : "Pedro");
            var opLower = op.ToLower();

            var usuarioDb = await _context.Usuarios
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Login.ToLower() == opLower || u.Nombre.ToLower() == opLower || u.Email.ToLower() == opLower);
            var nombreLower = usuarioDb?.Nombre?.Trim().ToLower();
            var loginLower = usuarioDb?.Login?.Trim().ToLower();

            var rutas = await _context.RutasTrabajo
                .Include(r => r.Puntos.OrderBy(p => p.Orden))
                .Where(r => r.Estado != "Cancelada" && (
                    (r.OperarioAsignado != null && (
                        r.OperarioAsignado.ToLower() == opLower ||
                        (loginLower != null && r.OperarioAsignado.ToLower() == loginLower) ||
                        (nombreLower != null && r.OperarioAsignado.ToLower() == nombreLower))) ||
                    (r.OperarioId != null && (
                        r.OperarioId.ToLower() == opLower ||
                        (loginLower != null && r.OperarioId.ToLower() == loginLower) ||
                        (nombreLower != null && r.OperarioId.ToLower() == nombreLower)))
                ))
                .OrderByDescending(r => r.FechaCreacion)
                .ToListAsync();

            await CompletarTitularesFaltantesAsync(rutas.SelectMany(r => r.Puntos));
            return Ok(rutas);
        }

        private async Task CompletarTitularesFaltantesAsync(IEnumerable<PuntoRutaTrabajo> puntos)
        {
            var lista = puntos.ToList();
            if (lista.Count == 0) return;

            var sinTitular = lista
                .Where(p => string.IsNullOrWhiteSpace(p.Titular) ||
                            p.Titular.Equals("Sin nombre", StringComparison.OrdinalIgnoreCase) ||
                            p.Titular.Equals("Usuario Registrado", StringComparison.OrdinalIgnoreCase) ||
                            p.Titular.Equals("Usuario Suministro", StringComparison.OrdinalIgnoreCase) ||
                            p.Titular.StartsWith("Titular Cód.", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (sinTitular.Count == 0) return;

            var idsCodigo = sinTitular.Where(p => p.IdCodigoFijo.HasValue).Select(p => p.IdCodigoFijo!.Value).Distinct().ToList();
            if (idsCodigo.Count > 0)
            {
                var nombresPorId = await _context.CodigosFijos
                    .Where(c => idsCodigo.Contains(c.IdCodigo) && c.Nombre != null && c.Nombre != "")
                    .Select(c => new { c.IdCodigo, c.Nombre })
                    .ToDictionaryAsync(c => c.IdCodigo, c => c.Nombre!.Trim());

                foreach (var p in sinTitular)
                {
                    if (p.IdCodigoFijo.HasValue && nombresPorId.TryGetValue(p.IdCodigoFijo.Value, out var nom) && !string.IsNullOrWhiteSpace(nom))
                    {
                        p.Titular = nom;
                    }
                }
            }

            var aunSinTitular = sinTitular
                .Where(p => (string.IsNullOrWhiteSpace(p.Titular) || p.Titular.StartsWith("Titular Cód.", StringComparison.OrdinalIgnoreCase))
                            && !string.IsNullOrWhiteSpace(p.CodigoSuministro))
                .ToList();

            if (aunSinTitular.Count > 0)
            {
                var cods = aunSinTitular.Select(p => p.CodigoSuministro!.Trim()).Distinct().ToList();
                var porCodSig = await _context.CodigosFijos
                    .Where(c => c.CodF_SIG != null && cods.Contains(c.CodF_SIG) && c.Nombre != null && c.Nombre != "")
                    .Select(c => new { c.CodF_SIG, c.Nombre })
                    .ToListAsync();

                foreach (var p in aunSinTitular)
                {
                    var match = porCodSig.FirstOrDefault(x => string.Equals(x.CodF_SIG, p.CodigoSuministro?.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (match != null && !string.IsNullOrWhiteSpace(match.Nombre))
                    {
                        p.Titular = match.Nombre.Trim();
                    }
                }
            }
        }

        public class AsignacionMasivaDto
        {
            public string TituloGeneral { get; set; } = string.Empty;
            public string Tipo { get; set; } = "Corte"; // "Corte" o "Reconexion"
            public string Prioridad { get; set; } = "Alta";
            public List<string> OperariosAsignados { get; set; } = new();
            public string? Observaciones { get; set; }
            public int? CantidadCuentas { get; set; } // Por ejemplo 100 cortes o 200 reconexiones
            public List<int>? IdsCodigosFijos { get; set; }
            public double? PartidaLatitud { get; set; }
            public double? PartidaLongitud { get; set; }
            public string? PartidaNombre { get; set; }
            public List<CrearPuntoDto> Puntos { get; set; } = new();
        }

        [HttpPost("optimizar-preview")]
        public async Task<IActionResult> OptimizarPreview([FromBody] OptimizarRutaRequestDto dto)
        {
            if (dto.Puntos == null || dto.Puntos.Count == 0)
                return BadRequest(new { error = "Debe proporcionar al menos un punto para optimizar la ruta con Dijkstra." });

            bool partidaAutomatica = dto.Partida == null ||
                (Math.Abs(dto.Partida.Latitud) < 0.0001 && Math.Abs(dto.Partida.Longitud) < 0.0001);

            var resultado = await _routingService.OptimizarRutaAsync(
                partidaAutomatica ? null : dto.Partida,
                dto.Puntos,
                partidaAutomatica);
            return Ok(resultado);
        }

        public class OptimizarRutaRequestDto
        {
            public DijkstraRoutingService.PuntoPartidaDto? Partida { get; set; }
            public List<DijkstraRoutingService.PuntoIntervencionDto> Puntos { get; set; } = new();
        }

        [HttpPost("asignacion-masiva")]
        public async Task<IActionResult> AsignacionMasiva([FromBody] AsignacionMasivaDto dto)
        {
            if (dto.OperariosAsignados == null || dto.OperariosAsignados.Count == 0)
                return BadRequest(new { error = "Debe seleccionar al menos un operario para la asignación masiva." });

            var esReconexion = dto.Tipo.Equals("Reconexion", StringComparison.OrdinalIgnoreCase) ||
                               dto.Tipo.Equals("Reconector", StringComparison.OrdinalIgnoreCase) ||
                               dto.Tipo.Equals("Reponedor", StringComparison.OrdinalIgnoreCase) ||
                               dto.Tipo.Equals("Reposicion", StringComparison.OrdinalIgnoreCase);
            var esCorte = !esReconexion;

            var puntosAIntervenir = new List<CrearPuntoDto>();
            var codigosActivosParaCorte = new List<CodigoFijo>();

            if (dto.IdsCodigosFijos != null && dto.IdsCodigosFijos.Count > 0)
            {
                var idsUnicos = dto.IdsCodigosFijos.Distinct().ToList();
                var codigos = await _context.CodigosFijos
                    .Include(c => c.Lote)
                        .ThenInclude(l => l!.Manzana)
                    .Where(c => idsUnicos.Contains(c.IdCodigo) && c.Latitud != null && c.Longitud != null)
                    .Where(esCorte ? CandidatosServicio.ElegiblesParaCorte() : CandidatosServicio.ParaTipo(dto.Tipo))
                    .ToListAsync();

                if (codigos.Count != idsUnicos.Count)
                    return Conflict(new { error = "La selección contiene suministros no disponibles para esta operación. Actualice la lista." });

                foreach (var c in codigos)
                {
                    if (esCorte && c.Estado == 1)
                    {
                        c.Estado = 2;
                        c.FechaCambioEstado = DateTime.UtcNow;
                        codigosActivosParaCorte.Add(c);
                    }
                    puntosAIntervenir.Add(new CrearPuntoDto
                    {
                        IdCodigoFijo = c.IdCodigo,
                        IdLote = c.IdLote,
                        CodigoSuministro = c.CodF_SIG ?? $"CF-{c.CodFijo}",
                        Titular = !string.IsNullOrWhiteSpace(c.Nombre) ? c.Nombre.Trim() : $"Titular Cód. #{c.CodFijo ?? c.IdCodigo}",
                        Lote = c.Lote != null ? $"Lote {c.Lote.NroLote}" : $"Lote {c.IdLote ?? c.IdCodigo}",
                        Direccion = $"UV {c.Lote?.Manzana?.UV ?? "S/N"} - MZA {c.Lote?.Manzana?.MZA ?? "S/N"}",
                        Latitud = c.Latitud!.Value,
                        Longitud = c.Longitud!.Value,
                        MontoDeuda = esCorte ? 350.00m : 0.00m,
                        Observaciones = esCorte ? "Orden de corte por mora" : "Pago verificado en caja"
                    });
                }
            }
            else if (dto.Puntos != null && dto.Puntos.Count > 0)
            {
                puntosAIntervenir.AddRange(dto.Puntos);
            }
            else if (dto.CantidadCuentas.HasValue && dto.CantidadCuentas.Value > 0)
            {
                int cant = Math.Min(dto.CantidadCuentas.Value, 1000);
                // Para cortes, priorizar marcados para corte (estado 2) y completar con suministros activos (estado 1).
                var codigosDb = await _context.CodigosFijos
                    .Include(c => c.Lote)
                        .ThenInclude(l => l!.Manzana)
                    .Where(c => c.Latitud != null && c.Longitud != null)
                    .Where(esCorte
                        ? CandidatosServicio.ElegiblesParaCorte()
                        : (esReconexion ? CandidatosServicio.ElegiblesParaReconexion() : CandidatosServicio.ParaTipo(dto.Tipo)))
                    .OrderByDescending(c => esReconexion ? (c.Estado == 0 ? 2 : (c.Estado == 3 ? 1 : 0)) : (c.Estado == 2 ? 1 : 0))
                    .ThenBy(c => c.IdCodigo)
                    .Take(cant)
                    .ToListAsync();

                foreach (var c in codigosDb)
                {
                    if (esCorte && c.Estado == 1)
                    {
                        c.Estado = 2;
                        c.FechaCambioEstado = DateTime.UtcNow;
                        codigosActivosParaCorte.Add(c);
                    }
                    else if (esReconexion && c.Estado != 0)
                    {
                        c.Estado = 0;
                        c.FechaCambioEstado = DateTime.UtcNow;
                    }
                    puntosAIntervenir.Add(new CrearPuntoDto
                    {
                        IdCodigoFijo = c.IdCodigo,
                        IdLote = c.IdLote,
                        CodigoSuministro = c.CodF_SIG ?? $"CF-{c.CodFijo}",
                        Titular = !string.IsNullOrWhiteSpace(c.Nombre) ? c.Nombre.Trim() : $"Titular Cód. #{c.CodFijo ?? c.IdCodigo}",
                        Lote = c.Lote != null ? $"Lote {c.Lote.NroLote}" : $"Lote {c.IdLote ?? c.IdCodigo}",
                        Direccion = $"UV {c.Lote?.Manzana?.UV ?? "S/N"} - MZA {c.Lote?.Manzana?.MZA ?? "S/N"}",
                        Latitud = c.Latitud!.Value,
                        Longitud = c.Longitud!.Value,
                        MontoDeuda = esCorte ? 350.00m : 0.00m,
                        Observaciones = esCorte ? "Orden de corte por mora" : "Pago verificado en caja"
                    });
                }
            }

            if (puntosAIntervenir.Count == 0)
            {
                var errMsg = dto.CantidadCuentas.HasValue && dto.CantidadCuentas.Value > 0
                    ? (esCorte
                        ? "No se encontraron suministros activos disponibles para asignar cortes."
                        : "No se encontraron suministros marcados como candidatos a reconexión. Marque primero los suministros cortados.")
                    : "Debe seleccionar las personas/puntos de servicio o indicar una cantidad de cuentas a intervenir.";
                return BadRequest(new { error = errMsg });
            }

            // Agrupar geográficamente por sector antes de dividir entre operarios para evitar cruces innecesarios
            if (dto.OperariosAsignados.Count > 1 && puntosAIntervenir.Count > 1)
            {
                double avgLat = puntosAIntervenir.Average(p => p.Latitud);
                double avgLng = puntosAIntervenir.Average(p => p.Longitud);
                puntosAIntervenir = puntosAIntervenir
                    .OrderBy(p => Math.Atan2(p.Latitud - avgLat, p.Longitud - avgLng))
                    .ThenBy(p => p.Latitud)
                    .ToList();
            }

            var totalOperarios = dto.OperariosAsignados.Count;
            var rutasCreadas = new List<RutaTrabajo>();
            var baseCount = await _context.RutasTrabajo.CountAsync();
            var prefijo = esReconexion ? "RR" : "RC";

            bool partidaAutomatica = !dto.PartidaLatitud.HasValue || !dto.PartidaLongitud.HasValue ||
                (Math.Abs(dto.PartidaLatitud.Value) < 0.0001 && Math.Abs(dto.PartidaLongitud.Value) < 0.0001);

            DijkstraRoutingService.PuntoPartidaDto? partidaBase = partidaAutomatica
                ? null
                : new DijkstraRoutingService.PuntoPartidaDto
                {
                    Latitud = dto.PartidaLatitud!.Value,
                    Longitud = dto.PartidaLongitud!.Value,
                    Nombre = !string.IsNullOrWhiteSpace(dto.PartidaNombre) ? dto.PartidaNombre : "Punto de Partida"
                };

            int offset = 0;
            for (int i = 0; i < totalOperarios; i++)
            {
                int tam = puntosAIntervenir.Count / totalOperarios + (i < puntosAIntervenir.Count % totalOperarios ? 1 : 0);
                if (tam <= 0) continue;

                var operario = dto.OperariosAsignados[i];
                var puntosParaEsteOperario = puntosAIntervenir.Skip(offset).Take(tam).ToList();
                offset += tam;

                var puntosDijkstra = puntosParaEsteOperario.Select(p => new DijkstraRoutingService.PuntoIntervencionDto
                {
                    IdCodigoFijo = p.IdCodigoFijo,
                    IdLote = p.IdLote,
                    CodigoSuministro = p.CodigoSuministro,
                    Lote = p.Lote,
                    Titular = p.Titular,
                    Direccion = p.Direccion,
                    Latitud = p.Latitud,
                    Longitud = p.Longitud,
                    MontoDeuda = p.MontoDeuda,
                    Observaciones = p.Observaciones
                }).ToList();

                var partidaOperario = partidaAutomatica
                    ? await ObtenerPartidaOperarioAsync(operario)
                    : partidaBase;
                bool usarAutoOperario = partidaAutomatica && partidaOperario == null;

                var optRes = await _routingService.OptimizarRutaAsync(partidaOperario, puntosDijkstra, usarAutoOperario);

                var codigo = $"{prefijo}-{DateTime.UtcNow.Year}-{(baseCount + i + 1):D3}";
                var nuevaRuta = new RutaTrabajo
                {
                    Codigo = codigo,
                    Titulo = $"{dto.TituloGeneral} ({operario})",
                    Tipo = dto.Tipo,
                    Estado = "Pendiente",
                    Prioridad = dto.Prioridad,
                    OperarioAsignado = operario,
                    OperarioId = operario,
                    CreadoPor = User.Identity?.Name ?? "Gerente de Operaciones",
                    FechaCreacion = DateTime.UtcNow,
                    FechaAsignacion = DateTime.UtcNow,
                    Observaciones = dto.Observaciones,
                    PartidaLatitud = optRes.Partida.Latitud,
                    PartidaLongitud = optRes.Partida.Longitud,
                    PartidaNombre = optRes.Partida.Nombre,
                    DistanciaTotalMetros = optRes.DistanciaTotalMetros,
                    TiempoEstimadoMinutos = optRes.TiempoEstimadoMinutos,
                    GeometriaRutaGeoJson = optRes.GeometriaGeoJson
                };

                foreach (var p in optRes.PuntosOrdenados)
                {
                    nuevaRuta.Puntos.Add(new PuntoRutaTrabajo
                    {
                        Orden = p.Orden,
                        IdCodigoFijo = p.IdCodigoFijo,
                        IdLote = p.IdLote,
                        CodigoSuministro = p.CodigoSuministro,
                        Lote = p.Lote,
                        Titular = p.Titular,
                        Direccion = p.Direccion,
                        Latitud = p.Latitud,
                        Longitud = p.Longitud,
                        MontoDeuda = p.MontoDeuda,
                        Estado = "Pendiente",
                        Observaciones = p.Observaciones
                    });
                }

                _context.RutasTrabajo.Add(nuevaRuta);
                rutasCreadas.Add(nuevaRuta);
            }

            await _context.SaveChangesAsync();

            foreach (var r in rutasCreadas)
            {
                await _hubContext.Clients.All.SendAsync("ReceiveRutaAsignada", r);
            }

            return Ok(new
            {
                mensaje = $"Se crearon y optimizaron con Dijkstra {rutasCreadas.Count} hojas de ruta distribuidas entre {totalOperarios} operarios.",
                totalRutas = rutasCreadas.Count,
                rutas = rutasCreadas
            });
        }

        public class CrearRutaDto
        {
            public string Titulo { get; set; } = string.Empty;
            public string Tipo { get; set; } = "Corte"; // "Corte" o "Reconexion"
            public string Prioridad { get; set; } = "Normal";
            public string OperarioAsignado { get; set; } = "Pedro";
            public string? Observaciones { get; set; }
            public List<CrearPuntoDto> Puntos { get; set; } = new();
        }

        public class CrearPuntoDto
        {
            public int? IdCodigoFijo { get; set; }
            public int? IdLote { get; set; }
            public string? CodigoSuministro { get; set; }
            public string? Lote { get; set; }
            public string? Titular { get; set; }
            public string? Direccion { get; set; }
            public double Latitud { get; set; }
            public double Longitud { get; set; }
            public decimal? MontoDeuda { get; set; }
            public string? Observaciones { get; set; }
        }

        [HttpPost]
        public async Task<IActionResult> Crear([FromBody] CrearRutaDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Titulo) || dto.Puntos.Count == 0)
            {
                return BadRequest(new { error = "La ruta debe tener un título y al menos un punto asignado." });
            }

            return await CrearTicket(new CrearTicketDto
            {
                Titulo = dto.Titulo,
                Tipo = dto.Tipo,
                Prioridad = dto.Prioridad,
                OperarioAsignado = dto.OperarioAsignado,
                Observaciones = dto.Observaciones,
                PuntosPersonalizados = dto.Puntos
            });
        }

        [HttpPut("{id:int}/iniciar")]
        public async Task<IActionResult> IniciarRuta(int id)
        {
            var ruta = await _context.RutasTrabajo.FindAsync(id);
            if (ruta == null) return NotFound(new { error = "Ruta no encontrada." });

            ruta.Estado = "EnProgreso";
            await _context.SaveChangesAsync();

            await _hubContext.Clients.All.SendAsync("ReceiveRutaActualizada", ruta);
            return Ok(new { success = true, estado = ruta.Estado });
        }

        public class EjecutarPuntoDto
        {
            public string? Observaciones { get; set; }
            public string? EvidenciaFotoUrl { get; set; }
            public double? LatitudMovil { get; set; }
            public double? LongitudMovil { get; set; }
            public decimal? LecturaMedidor { get; set; }
            public string? EstadoFinal { get; set; } // "Cortado", "Reconectado", "Observado"
            public string? MotivoObservacion { get; set; }
            public List<string>? Fotos { get; set; }
        }

        [HttpPut("{rutaId:int}/puntos/{puntoId:int}/ejecutar")]
        public async Task<IActionResult> EjecutarPunto(int rutaId, int puntoId, [FromBody] EjecutarPuntoDto? body)
        {
            var ruta = await _context.RutasTrabajo
                .Include(r => r.Puntos)
                .FirstOrDefaultAsync(r => r.Id == rutaId);

            if (ruta == null) return NotFound(new { error = "Ruta no encontrada." });

            var punto = ruta.Puntos.FirstOrDefault(p => p.Id == puntoId);
            if (punto == null) return NotFound(new { error = "Punto de ruta no encontrado." });

            // Registrar ubicación y distancia GPS del dispositivo (sin bloquear el cierre cuando se opera fuera de San Ignacio)
            if (body?.LatitudMovil.HasValue == true && body.LongitudMovil.HasValue == true)
            {
                double dist = DijkstraRoutingService.CalcularHaversine(body.LatitudMovil.Value, body.LongitudMovil.Value, punto.Latitud, punto.Longitud);
                punto.LatitudEjecucion = body.LatitudMovil.Value;
                punto.LongitudEjecucion = body.LongitudMovil.Value;
                punto.DistanciaAntifraudeMetros = Math.Round(dist, 1);
            }

            if (body?.LecturaMedidor.HasValue == true)
                punto.LecturaMedidor = body.LecturaMedidor.Value;

            if (!string.IsNullOrWhiteSpace(body?.MotivoObservacion))
                punto.MotivoObservacion = body.MotivoObservacion;

            if (body?.Fotos != null && body.Fotos.Count > 0)
                punto.FotosEvidenciasJson = System.Text.Json.JsonSerializer.Serialize(body.Fotos);

            var esRutaCorte = ruta.Tipo.Contains("Corte", StringComparison.OrdinalIgnoreCase) ||
                              ruta.Tipo.Contains("Cortador", StringComparison.OrdinalIgnoreCase);
            var estadoFinal = !string.IsNullOrWhiteSpace(body?.EstadoFinal)
                ? body!.EstadoFinal!
                : (esRutaCorte ? "Cortado" : "Reconectado");
            punto.EstadoFinal = estadoFinal;
            punto.FechaEjecucion = DateTime.UtcNow;

            if (!string.IsNullOrWhiteSpace(body?.Observaciones))
                punto.Observaciones = body.Observaciones;

            int? idCodigoActualizado = null;
            int? nuevoEstadoServicio = null;

            if (estadoFinal.Equals("Observado", StringComparison.OrdinalIgnoreCase))
            {
                punto.Estado = "Observado";
            }
            else
            {
                punto.Estado = "Completado";

                // Actualizar estado real en dbo.CodigosFijos (3=Cortado, 1=Normal)
                CodigoFijo? codigoFijo = null;
                if (punto.IdCodigoFijo.HasValue)
                {
                    codigoFijo = await _context.CodigosFijos.FindAsync(punto.IdCodigoFijo.Value);
                }
                else if (!string.IsNullOrWhiteSpace(punto.CodigoSuministro))
                {
                    codigoFijo = await _context.CodigosFijos.FirstOrDefaultAsync(c => c.CodF_SIG == punto.CodigoSuministro);
                }

                if (codigoFijo != null)
                {
                    var nuevoByte = (byte)(esRutaCorte || estadoFinal.Contains("Cort", StringComparison.OrdinalIgnoreCase) ? 3 : 1);
                    codigoFijo.Estado = nuevoByte;
                    codigoFijo.EstadoVerificado = true;
                    codigoFijo.FechaCambioEstado = DateTime.UtcNow;
                    idCodigoActualizado = codigoFijo.IdCodigo;
                    nuevoEstadoServicio = nuevoByte;
                }
            }

            // If the route was still "Pendiente", change to "EnProgreso"
            if (ruta.Estado == "Pendiente")
                ruta.Estado = "EnProgreso";

            // Check if all points are now done
            bool todosCompletados = ruta.Puntos.All(p => p.Estado == "Completado" || p.Estado == "Ejecutado" || p.Estado == "Observado" || p.Estado == "Omitido");
            if (todosCompletados)
            {
                ruta.Estado = "Completada";
                ruta.FechaCompletado = DateTime.UtcNow;
            }

            await _context.SaveChangesAsync();

            // Real-time broadcast
            await _hubContext.Clients.All.SendAsync("ReceivePuntoActualizado", new
            {
                rutaId,
                puntoId,
                estado = punto.Estado,
                estadoFinal = punto.EstadoFinal,
                rutaEstado = ruta.Estado,
                todosCompletados
            });

            if (idCodigoActualizado.HasValue && nuevoEstadoServicio.HasValue)
            {
                await _hubContext.Clients.All.SendAsync("ReceiveEstadoServicioActualizado", new
                {
                    idCodigo = idCodigoActualizado.Value,
                    estado = nuevoEstadoServicio.Value
                });
            }

            return Ok(new
            {
                success = true,
                puntoEstado = punto.Estado,
                estadoFinal = punto.EstadoFinal,
                distanciaAntifraudeMetros = punto.DistanciaAntifraudeMetros,
                rutaEstado = ruta.Estado,
                todosCompletados
            });
        }

        public class RegistrarCorteMovilDto
        {
            public int RutaId { get; set; }
            public int PuntoId { get; set; }
            public double LatitudEnvio { get; set; }
            public double LongitudEnvio { get; set; }
            public DateTime? FechaHoraUtc { get; set; }
            public decimal? AvanceMedidor { get; set; }
            public string EstadoIntervencion { get; set; } = "Cortado";
            public string? MotivoObservacion { get; set; }
            public string? Observaciones { get; set; }
            public List<string>? FotosEvidencia { get; set; }
        }

        [HttpPost("/api/cortes/registrar")]
        public async Task<IActionResult> RegistrarCorteMovil([FromBody] RegistrarCorteMovilDto dto)
        {
            var body = new EjecutarPuntoDto
            {
                LatitudMovil = dto.LatitudEnvio,
                LongitudMovil = dto.LongitudEnvio,
                LecturaMedidor = dto.AvanceMedidor,
                EstadoFinal = dto.EstadoIntervencion,
                MotivoObservacion = dto.MotivoObservacion,
                Observaciones = dto.Observaciones,
                Fotos = dto.FotosEvidencia
            };

            return await EjecutarPunto(dto.RutaId, dto.PuntoId, body);
        }

        [HttpGet("zonas")]
        public async Task<IActionResult> ObtenerZonas()
        {
            var manzanas = await _context.Manzanas
                .Where(m => !string.IsNullOrEmpty(m.UV))
                .Select(m => new { m.IdManzana, m.UV, m.MZA, m.UV_MZA })
                .Distinct()
                .OrderBy(m => m.UV)
                .ThenBy(m => m.MZA)
                .Take(200)
                .ToListAsync();

            var uvs = manzanas
                .Where(m => !string.IsNullOrWhiteSpace(m.UV))
                .Select(m => m.UV!)
                .Distinct()
                .OrderBy(x => x)
                .ToList();

            return Ok(new
            {
                uvs,
                manzanas
            });
        }

        [HttpGet("entidades-disponibles")]
        public async Task<IActionResult> ObtenerEntidadesDisponibles(
            [FromQuery] string? tipo,
            [FromQuery] string? uv,
            [FromQuery] string? mza,
            [FromQuery] string? busqueda,
            [FromQuery] int limite = 100)
        {
            var query = _context.CodigosFijos
                .Include(c => c.Lote)
                    .ThenInclude(l => l!.Manzana)
                .Where(c => c.Latitud != null && c.Longitud != null)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(uv))
            {
                query = query.Where(c => c.Lote != null && c.Lote.Manzana != null && c.Lote.Manzana.UV == uv);
            }

            if (!string.IsNullOrWhiteSpace(mza))
            {
                query = query.Where(c => c.Lote != null && c.Lote.Manzana != null && c.Lote.Manzana.MZA == mza);
            }

            if (!string.IsNullOrWhiteSpace(busqueda))
            {
                query = query.Where(c =>
                    (c.Nombre != null && c.Nombre.Contains(busqueda)) ||
                    (c.CodF_SIG != null && c.CodF_SIG.Contains(busqueda)) ||
                    (c.CodFijo != null && c.CodFijo.ToString()!.Contains(busqueda)) ||
                    (c.Lote != null && c.Lote.NroLote != null && c.Lote.NroLote.Contains(busqueda)));
            }

            var esCorteQuery = string.Equals(tipo, "Corte", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(tipo, "Cortador", StringComparison.OrdinalIgnoreCase);
            var esReconexionQuery = string.Equals(tipo, "Reconexion", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(tipo, "Reconector", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(tipo, "Reponedor", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(tipo, "Reposicion", StringComparison.OrdinalIgnoreCase);

            query = query.Where(esCorteQuery
                ? CandidatosServicio.ElegiblesParaCorte()
                : (esReconexionQuery
                    ? CandidatosServicio.ElegiblesParaReconexion()
                    : CandidatosServicio.ParaTipo(tipo)));

            var items = await query
                .OrderByDescending(c => esReconexionQuery
                    ? (c.Estado == 0 ? 2 : (c.Estado == 3 ? 1 : 0))
                    : (c.Estado == 2 ? 1 : 0))
                .ThenBy(c => c.Lote != null && c.Lote.Manzana != null ? c.Lote.Manzana.UV : "")
                .ThenBy(c => c.Lote != null && c.Lote.Manzana != null ? c.Lote.Manzana.MZA : "")
                .ThenBy(c => c.Lote != null ? c.Lote.NroLote : "")
                .Take(Math.Min(limite, 500))
                .Select(c => new
                {
                    c.IdCodigo,
                    CodigoSuministro = c.CodF_SIG ?? $"CF-{c.CodFijo}",
                    CodFijo = c.CodFijo,
                    Titular = !string.IsNullOrWhiteSpace(c.Nombre) ? c.Nombre : $"Titular Cód. #{c.CodFijo ?? c.IdCodigo}",
                    Estado = (int)c.Estado,
                    IdLote = c.IdLote,
                    NroLote = c.Lote != null ? c.Lote.NroLote : null,
                    UV = c.Lote != null && c.Lote.Manzana != null ? c.Lote.Manzana.UV : null,
                    MZA = c.Lote != null && c.Lote.Manzana != null ? c.Lote.Manzana.MZA : null,
                    Latitud = c.Latitud!.Value,
                    Longitud = c.Longitud!.Value,
                    Direccion = "UV " + (c.Lote != null && c.Lote.Manzana != null && c.Lote.Manzana.UV != null ? c.Lote.Manzana.UV : "S/N")
                        + " - MZA " + (c.Lote != null && c.Lote.Manzana != null && c.Lote.Manzana.MZA != null ? c.Lote.Manzana.MZA : "S/N")
                        + " - Lote " + (c.Lote != null && c.Lote.NroLote != null ? c.Lote.NroLote : "S/N"),
                    MontoDeuda = esCorteQuery ? 385.50m : 0.00m
                })
                .ToListAsync();

            return Ok(items);
        }

        // Solo cambia un suministro existente: Cortado (3) -> candidato a reconexión (0).
        [Microsoft.AspNetCore.Authorization.Authorize(Roles = "Administrador")]
        [HttpPut("codigos/{id:int}/candidato-reconexion")]
        public async Task<IActionResult> MarcarCandidatoReconexion(int id)
        {
            var actualizado = await _context.CodigosFijos
                .Where(CandidatosServicio.PuedePasarAReconexion(id))
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Estado, (byte)0)
                    .SetProperty(c => c.EstadoVerificado, true)
                    .SetProperty(c => c.FechaCambioEstado, DateTime.UtcNow));
            if (actualizado == 0)
            {
                if (!await _context.CodigosFijos.AnyAsync(c => c.IdCodigo == id))
                    return NotFound(new { error = "No existe el suministro." });
                return Conflict(new { error = "Solo un suministro en estado Cortado puede pasar a candidato a reconexión. Actualice la lista." });
            }
            await _hubContext.Clients.All.SendAsync("ReceiveEstadoServicioActualizado", new { idCodigo = id, estado = 0 });
            return Ok(new { idCodigo = id, estado = 0 });
        }

        public class CambiarEstadoCodigoDto
        {
            public int Estado { get; set; }
        }

        [HttpPut("codigos/{id:int}/estado")]
        public async Task<IActionResult> CambiarEstadoCodigo(int id, [FromBody] CambiarEstadoCodigoDto dto)
        {
            if (dto == null || dto.Estado < 0 || dto.Estado > 5)
                return BadRequest(new { error = "El estado debe estar entre 0 y 5 (0=Para reconexión, 1=Normal, 2=Para corte, 3=Cortado)." });

            var codigo = await _context.CodigosFijos.FindAsync(id);
            if (codigo == null)
                return NotFound(new { error = "No existe el suministro especificado." });

            codigo.Estado = (byte)dto.Estado;
            codigo.EstadoVerificado = true;
            codigo.FechaCambioEstado = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            await _hubContext.Clients.All.SendAsync("ReceiveEstadoServicioActualizado", new { idCodigo = id, estado = dto.Estado });

            var texto = dto.Estado switch
            {
                0 => "Para reconexión",
                1 => "Normal (Con Agua)",
                2 => "Para corte",
                3 => "Cortado (Sin Agua)",
                4 => "Baja parcial",
                5 => "Baja total",
                _ => $"Estado {dto.Estado}"
            };

            return Ok(new
            {
                success = true,
                idCodigo = id,
                estado = dto.Estado,
                estadoTexto = texto,
                mensaje = $"Estado del suministro #{codigo.CodFijo ?? id} actualizado a: {texto}."
            });
        }

        public class CrearTicketDto
        {
            public string Titulo { get; set; } = string.Empty;
            public string Tipo { get; set; } = "Corte";
            public string Prioridad { get; set; } = "Normal";
            public string OperarioAsignado { get; set; } = string.Empty;
            public string? Observaciones { get; set; }
            public double? PartidaLatitud { get; set; }
            public double? PartidaLongitud { get; set; }
            public string? PartidaNombre { get; set; }
            public List<int> IdsCodigosFijos { get; set; } = new();
            public List<CrearPuntoDto> PuntosPersonalizados { get; set; } = new();
        }

        [HttpPost("crear-ticket")]
        public async Task<IActionResult> CrearTicket([FromBody] CrearTicketDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.OperarioAsignado))
                return BadRequest(new { error = "Debe seleccionar un operario técnico responsable." });

            if (dto.IdsCodigosFijos.Count == 0 && dto.PuntosPersonalizados.Count == 0)
                return BadRequest(new { error = "Debe seleccionar al menos una casa, lote o zona para crear la orden." });

            var puntos = new List<CrearPuntoDto>();

            if (dto.IdsCodigosFijos.Count > 0)
            {
                var idsUnicos = dto.IdsCodigosFijos.Distinct().ToList();
                var codigos = await _context.CodigosFijos
                    .Include(c => c.Lote)
                        .ThenInclude(l => l!.Manzana)
                    .Where(c => idsUnicos.Contains(c.IdCodigo) && c.Latitud != null && c.Longitud != null)
                    .ToListAsync();

                var esCorte = string.Equals(dto.Tipo, "Corte", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(dto.Tipo, "Cortador", StringComparison.OrdinalIgnoreCase);

                bool seleccionValida = codigos.Count == idsUnicos.Count && (esCorte
                    ? codigos.All(c => c.Estado == 2 || c.Estado == 1)
                    : codigos.All(c => c.Estado == 0 || c.Estado == 3 || c.Estado == 1));

                if (!seleccionValida)
                    return Conflict(new { error = "La selección contiene suministros no disponibles para esta operación. Actualice la lista." });

                foreach (var c in codigos)
                {
                    if (esCorte && c.Estado == 1)
                    {
                        c.Estado = 2;
                        c.FechaCambioEstado = DateTime.UtcNow;
                    }
                    else if (!esCorte && c.Estado != 0)
                    {
                        c.Estado = 0;
                        c.FechaCambioEstado = DateTime.UtcNow;
                    }
                    puntos.Add(new CrearPuntoDto
                    {
                        IdCodigoFijo = c.IdCodigo,
                        IdLote = c.IdLote,
                        CodigoSuministro = c.CodF_SIG ?? $"CF-{c.CodFijo}",
                        Titular = !string.IsNullOrWhiteSpace(c.Nombre) ? c.Nombre.Trim() : $"Titular Cód. #{c.CodFijo ?? c.IdCodigo}",
                        Lote = c.Lote != null ? $"Lote {c.Lote.NroLote}" : "Lote S/N",
                        Direccion = $"UV {c.Lote?.Manzana?.UV ?? "S/N"} - MZA {c.Lote?.Manzana?.MZA ?? "S/N"}",
                        Latitud = c.Latitud!.Value,
                        Longitud = c.Longitud!.Value,
                        MontoDeuda = esCorte ? 385.50m : 0.00m,
                        Observaciones = dto.Observaciones
                    });
                }
            }

            if (dto.PuntosPersonalizados.Count > 0)
            {
                puntos.AddRange(dto.PuntosPersonalizados);
            }

            if (puntos.Count == 0) return BadRequest(new { error = "No hay puntos geográficos disponibles para crear la ruta." });

            bool partidaAutomatica = !dto.PartidaLatitud.HasValue || !dto.PartidaLongitud.HasValue ||
                (Math.Abs(dto.PartidaLatitud.Value) < 0.0001 && Math.Abs(dto.PartidaLongitud.Value) < 0.0001);

            DijkstraRoutingService.PuntoPartidaDto? partida = partidaAutomatica
                ? await ObtenerPartidaOperarioAsync(dto.OperarioAsignado)
                : new DijkstraRoutingService.PuntoPartidaDto
                {
                    Latitud = dto.PartidaLatitud!.Value,
                    Longitud = dto.PartidaLongitud!.Value,
                    Nombre = !string.IsNullOrWhiteSpace(dto.PartidaNombre) ? dto.PartidaNombre : "Punto de Partida"
                };

            if (partida != null)
            {
                partidaAutomatica = false;
            }

            var puntosDijkstra = puntos.Select(p => new DijkstraRoutingService.PuntoIntervencionDto
            {
                IdCodigoFijo = p.IdCodigoFijo,
                IdLote = p.IdLote,
                CodigoSuministro = p.CodigoSuministro,
                Lote = p.Lote,
                Titular = p.Titular,
                Direccion = p.Direccion,
                Latitud = p.Latitud,
                Longitud = p.Longitud,
                MontoDeuda = p.MontoDeuda,
                Observaciones = p.Observaciones
            }).ToList();

            var optRes = await _routingService.OptimizarRutaAsync(partida, puntosDijkstra, partidaAutomatica);

            var baseCount = await _context.RutasTrabajo.CountAsync() + 1;
            var esReconexion = string.Equals(dto.Tipo, "Reconexion", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(dto.Tipo, "Reconector", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(dto.Tipo, "Reponedor", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(dto.Tipo, "Reposicion", StringComparison.OrdinalIgnoreCase);
            var prefijo = esReconexion ? "TK-REC" : "TK-COR";
            var codigo = $"{prefijo}-{DateTime.UtcNow.Year}-{baseCount:D4}";

            var nuevaRuta = new RutaTrabajo
            {
                Codigo = codigo,
                Titulo = string.IsNullOrWhiteSpace(dto.Titulo) ? $"Orden #{codigo} ({dto.Tipo})" : dto.Titulo,
                Tipo = dto.Tipo,
                Estado = "Pendiente",
                Prioridad = dto.Prioridad,
                OperarioAsignado = dto.OperarioAsignado,
                OperarioId = dto.OperarioAsignado,
                CreadoPor = User.Identity?.Name ?? "Administrador SIG",
                FechaCreacion = DateTime.UtcNow,
                FechaAsignacion = DateTime.UtcNow,
                Observaciones = dto.Observaciones,
                PartidaLatitud = optRes.Partida.Latitud,
                PartidaLongitud = optRes.Partida.Longitud,
                PartidaNombre = optRes.Partida.Nombre,
                DistanciaTotalMetros = optRes.DistanciaTotalMetros,
                TiempoEstimadoMinutos = optRes.TiempoEstimadoMinutos,
                GeometriaRutaGeoJson = optRes.GeometriaGeoJson
            };

            foreach (var p in optRes.PuntosOrdenados)
            {
                nuevaRuta.Puntos.Add(new PuntoRutaTrabajo
                {
                    Orden = p.Orden,
                    IdCodigoFijo = p.IdCodigoFijo,
                    IdLote = p.IdLote,
                    CodigoSuministro = p.CodigoSuministro,
                    Lote = p.Lote,
                    Titular = p.Titular,
                    Direccion = p.Direccion,
                    Latitud = p.Latitud,
                    Longitud = p.Longitud,
                    MontoDeuda = p.MontoDeuda,
                    Estado = "Pendiente",
                    Observaciones = p.Observaciones
                });
            }

            _context.RutasTrabajo.Add(nuevaRuta);
            await _context.SaveChangesAsync();

            await _hubContext.Clients.All.SendAsync("ReceiveRutaAsignada", nuevaRuta);

            return Ok(new
            {
                mensaje = $"Ticket {nuevaRuta.Codigo} optimizado exitosamente con Dijkstra sobre ejes viales ({nuevaRuta.DistanciaTotalMetros} m, ~{nuevaRuta.TiempoEstimadoMinutos} min) para {nuevaRuta.OperarioAsignado}.",
                ruta = nuevaRuta
            });
        }

        private async Task<DijkstraRoutingService.PuntoPartidaDto?> ObtenerPartidaOperarioAsync(string? operario)
        {
            if (string.IsNullOrWhiteSpace(operario))
                return null;

            var opNorm = operario.Trim();
            var pos = await _context.TrackingPosiciones
                .AsNoTracking()
                .Where(t => (t.OperarioId == opNorm || t.NombreOperario == opNorm)
                            && t.Latitud >= -16.45 && t.Latitud <= -16.30
                            && t.Longitud >= -61.05 && t.Longitud <= -60.90)
                .OrderByDescending(t => t.Timestamp)
                .FirstOrDefaultAsync();

            if (pos == null)
                return null;

            return new DijkstraRoutingService.PuntoPartidaDto
            {
                Latitud = pos.Latitud,
                Longitud = pos.Longitud,
                Nombre = $"Ubicación GPS de {(!string.IsNullOrWhiteSpace(pos.NombreOperario) ? pos.NombreOperario : opNorm)}"
            };
        }
    }
}
