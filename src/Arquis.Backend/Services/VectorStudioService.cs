using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Arquis.Backend.Data;
using Arquis.Backend.Hubs;
using Arquis.Backend.Models.Entities;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite;
using NetTopologySuite.Algorithm;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;

namespace Arquis.Backend.Services;

public sealed class VectorStudioService(
    ArquisDbContext context,
    GeoDataService geoData,
    DijkstraRoutingService routingService,
    IHubContext<TrackingHub> hubContext)
{
    private static readonly GeometryFactory GeomFactory = NtsGeometryServices.Instance.CreateGeometryFactory(4326);

    private static readonly string[] DefaultFirstNames =
    [
        "Carlos Alberto", "María Elena", "Juan Pablo", "Ana Lucía", "Jorge Luis",
        "Rosa María", "Luis Fernando", "Carmen Julia", "José Antonio", "Patricia",
        "Miguel Ángel", "Claudia", "Roberto", "Gabriela", "Óscar", "Teresa"
    ];

    private static readonly string[] DefaultLastNames =
    [
        "Justiniano", "Saucedo", "Rojas", "Hurtado", "Montaño", "Camargo",
        "Dorado", "Ribera", "Pardo", "Vaca", "Suárez", "Menacho", "Banegas", "Chávez"
    ];

    public sealed class PreviewCodesRequest
    {
        public string Layer { get; set; } = "codigosfijos";
        public string? GeometryType { get; set; }
        public string? CoordinatesJson { get; set; }
        public double? Latitud { get; set; }
        public double? Longitud { get; set; }
        public string? UvHint { get; set; }
    }

    public sealed class CreateVectorRequest
    {
        public string Layer { get; set; } = "lotes";
        public string? GeometryType { get; set; }
        public string? CoordinatesJson { get; set; }
        public string? Wkt { get; set; }
        public Dictionary<string, JsonElement>? Properties { get; set; }
        public bool AutoAssignCodes { get; set; } = true;
        public bool AutoEnrichContext { get; set; } = true;

        // Opciones combinadas para registro integral desde el Panel de Operador
        public bool CrearSuministroAgua { get; set; } = false;
        public string? TitularAgua { get; set; }
        public byte EstadoAgua { get; set; } = 1;
    }

    public sealed class UpdateVectorRequest
    {
        public string? GeometryType { get; set; }
        public string? CoordinatesJson { get; set; }
        public string? Wkt { get; set; }
        public Dictionary<string, JsonElement>? Properties { get; set; }
        public bool RecalcularRelacionEspacial { get; set; } = true;
    }

    public sealed class SubdividirManzanaRequest
    {
        public int CantidadObjetivo { get; set; } = 8;
        public bool CrearConexionesAgua { get; set; } = true;
        public byte EstadoInicialAgua { get; set; } = 1;
    }

    public sealed class DeleteBboxRequest
    {
        public double MinLon { get; set; }
        public double MinLat { get; set; }
        public double MaxLon { get; set; }
        public double MaxLat { get; set; }
        public List<string>? Layers { get; set; }
        public bool SoloGenerados { get; set; } = false;
    }

    public async Task<object> ObtenerResumenAsync(CancellationToken ct)
    {
        var totalManzanas = await context.Manzanas.CountAsync(ct);
        var totalLotes = await context.Lotes.CountAsync(ct);
        var totalCodigos = await context.CodigosFijos.CountAsync(ct);
        var totalVias = await context.Vias.CountAsync(ct);

        var genManzanas = await context.Manzanas.CountAsync(m => m.IdOrigen >= 9000, ct);
        var genLotes = await context.Lotes.CountAsync(l => l.IdOrigen >= 80000, ct);
        var genCodigos = await context.CodigosFijos.CountAsync(c => c.CodF_SQL != null && c.CodF_SQL == c.CodFijo, ct);
        var genVias = await context.Vias.CountAsync(v => v.OSMID != null && v.OSMID.StartsWith("v-"), ct);

        var uvs = await context.Manzanas
            .Where(m => m.UV != null && m.UV != "")
            .Select(m => m.UV!)
            .Distinct()
            .OrderBy(u => u)
            .Take(100)
            .ToListAsync(ct);

        return new
        {
            totales = new
            {
                manzanas = totalManzanas,
                lotes = totalLotes,
                codigosfijos = totalCodigos,
                vias = totalVias
            },
            generados = new
            {
                manzanas = genManzanas,
                lotes = genLotes,
                codigosfijos = genCodigos,
                vias = genVias,
                total = genManzanas + genLotes + genCodigos + genVias
            },
            uvs
        };
    }

    public async Task<Dictionary<string, object?>> PreviewCodesAsync(PreviewCodesRequest req, CancellationToken ct)
    {
        var layer = NormalizeLayerKey(req.Layer);
        Geometry? geom = null;

        if (!string.IsNullOrWhiteSpace(req.CoordinatesJson) && !string.IsNullOrWhiteSpace(req.GeometryType))
        {
            geom = ParseGeometry(req.GeometryType, req.CoordinatesJson, null);
        }
        else if (req.Latitud.HasValue && req.Longitud.HasValue)
        {
            geom = GeomFactory.CreatePoint(new Coordinate(req.Longitud.Value, req.Latitud.Value));
            geom.SRID = 4326;
        }

        return layer switch
        {
            "manzanas" => await BuildManzanaCodesAsync(geom, req.UvHint, ct),
            "lotes" => await BuildLoteCodesAsync(geom, ct),
            "codigosfijos" => await BuildCodigoFijoCodesAsync(geom, autoName: true, ct),
            "vias" => await BuildViaCodesAsync(ct),
            _ => throw new KeyNotFoundException("Capa no válida.")
        };
    }

    public async Task<object> CreateFeatureAsync(CreateVectorRequest req, CancellationToken ct)
    {
        var layer = NormalizeLayerKey(req.Layer);
        var defaultGeomType = layer switch
        {
            "manzanas" or "lotes" => "Polygon",
            "vias" => "LineString",
            _ => "Point"
        };

        var geom = ParseGeometry(req.GeometryType ?? defaultGeomType, req.CoordinatesJson, req.Wkt)
            ?? throw new InvalidOperationException("La geometría enviada es vacía o inválida.");

        var props = req.Properties ?? new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        int createdId;
        int? extraCodigoId = null;

        switch (layer)
        {
            case "manzanas":
            {
                if (geom is not Polygon && geom is not MultiPolygon)
                    throw new InvalidOperationException("Una Manzana requiere una geometría de polígono.");

                var auto = req.AutoAssignCodes
                    ? await BuildManzanaCodesAsync(geom, GetPropString(props, "UV"), ct)
                    : new Dictionary<string, object?>();

                var uv = FirstNonEmpty(GetPropString(props, "UV"), auto.GetValueOrDefault("UV")?.ToString(), "105")!;
                var mza = FirstNonEmpty(GetPropString(props, "MZA"), auto.GetValueOrDefault("MZA")?.ToString(), "001")!;
                var uvMza = FirstNonEmpty(GetPropString(props, "UV_MZA"), $"{uv}-{mza}")!;
                var idOrigen = GetPropInt(props, "IdOrigen") ?? (auto.GetValueOrDefault("IdOrigen") as int?) ?? (9000 + ExtractFirstInt(mza, 1));

                var entity = new Manzana
                {
                    UV = uv,
                    MZA = mza,
                    UV_MZA = uvMza,
                    IdOrigen = idOrigen,
                    Geom = geom
                };
                context.Manzanas.Add(entity);
                await context.SaveChangesAsync(ct);
                createdId = entity.IdManzana;
                break;
            }

            case "lotes":
            {
                if (geom is not Polygon && geom is not MultiPolygon)
                    throw new InvalidOperationException("Un Lote requiere una geometría de polígono.");

                var auto = req.AutoAssignCodes
                    ? await BuildLoteCodesAsync(geom, ct)
                    : new Dictionary<string, object?>();

                var idManzana = GetPropInt(props, "IdManzana") ?? (auto.GetValueOrDefault("IdManzana") as int?);
                if (idManzana.HasValue && !await context.Manzanas.AnyAsync(m => m.IdManzana == idManzana.Value, ct))
                    idManzana = auto.GetValueOrDefault("IdManzana") as int?;

                var nroLote = FirstNonEmpty(GetPropString(props, "NroLote"), auto.GetValueOrDefault("NroLote")?.ToString(), "01")!;
                var idOrigen = GetPropInt(props, "IdOrigen") ?? (auto.GetValueOrDefault("IdOrigen") as int?) ?? (80000 + ExtractFirstInt(nroLote, 1));

                var entity = new Lote
                {
                    NroLote = nroLote,
                    IdManzana = idManzana,
                    IdOrigen = idOrigen,
                    Geom = geom
                };
                context.Lotes.Add(entity);
                await context.SaveChangesAsync(ct);
                createdId = entity.IdLote;

                if (req.CrearSuministroAgua)
                {
                    var interior = geom.InteriorPoint;
                    var pt = GeomFactory.CreatePoint(new Coordinate(interior.X, interior.Y));
                    pt.SRID = 4326;
                    var cfAuto = await BuildCodigoFijoCodesAsync(pt, req.AutoEnrichContext, ct, entity.IdLote);
                    var codFijo = (cfAuto.GetValueOrDefault("CodFijo") as int?) ?? 60001;
                    var cfEntity = new CodigoFijo
                    {
                        IdLote = entity.IdLote,
                        CodFijo = codFijo,
                        CodF_SQL = codFijo,
                        CodF_SIG = cfAuto.GetValueOrDefault("CodF_SIG")?.ToString() ?? $"105-01-{nroLote}",
                        Nombre = FirstNonEmpty(req.TitularAgua, GetPropString(props, "Titular"), cfAuto.GetValueOrDefault("Nombre")?.ToString(), "Abonado Registrado"),
                        Estado = req.EstadoAgua,
                        EstadoVerificado = true,
                        FechaCambioEstado = DateTime.UtcNow,
                        Longitud = Math.Round(pt.X, 7),
                        Latitud = Math.Round(pt.Y, 7),
                        Geom = pt
                    };
                    context.CodigosFijos.Add(cfEntity);
                    await context.SaveChangesAsync(ct);
                    extraCodigoId = cfEntity.IdCodigo;
                }
                break;
            }

            case "codigosfijos":
            {
                var pt = geom as Point ?? geom.InteriorPoint;
                pt.SRID = 4326;

                var auto = req.AutoAssignCodes
                    ? await BuildCodigoFijoCodesAsync(pt, req.AutoEnrichContext, ct)
                    : new Dictionary<string, object?>();

                var idLote = GetPropInt(props, "IdLote") ?? (auto.GetValueOrDefault("IdLote") as int?);
                if (idLote.HasValue && !await context.Lotes.AnyAsync(l => l.IdLote == idLote.Value, ct))
                    idLote = auto.GetValueOrDefault("IdLote") as int?;

                var codFijo = GetPropInt(props, "CodFijo") ?? (auto.GetValueOrDefault("CodFijo") as int?) ?? 60001;
                var codFSql = GetPropInt(props, "CodF_SQL") ?? codFijo;
                var codFSig = FirstNonEmpty(GetPropString(props, "CodF_SIG"), auto.GetValueOrDefault("CodF_SIG")?.ToString(), $"105-01-01")!;
                var nombre = FirstNonEmpty(
                    GetPropString(props, "Nombre"),
                    GetPropString(props, "Titular"),
                    auto.GetValueOrDefault("Nombre")?.ToString(),
                    "Propietario Registrado")!;
                var estadoInt = GetPropInt(props, "Estado") ?? 1;
                var estadoByte = (byte)Math.Clamp(estadoInt, 0, 255);
                var verificado = GetPropBool(props, "EstadoVerificado") ?? true;

                var entity = new CodigoFijo
                {
                    CodFijo = codFijo,
                    CodF_SQL = codFSql,
                    CodF_SIG = codFSig,
                    Nombre = nombre,
                    Estado = estadoByte,
                    EstadoVerificado = verificado,
                    FechaCambioEstado = DateTime.UtcNow,
                    IdLote = idLote,
                    Longitud = Math.Round(pt.X, 7),
                    Latitud = Math.Round(pt.Y, 7),
                    Geom = pt
                };
                context.CodigosFijos.Add(entity);
                await context.SaveChangesAsync(ct);
                createdId = entity.IdCodigo;
                break;
            }

            case "vias":
            {
                if (geom is not LineString && geom is not MultiLineString)
                    throw new InvalidOperationException("Una Vía requiere una geometría de línea (al menos 2 puntos).");

                var auto = req.AutoAssignCodes
                    ? await BuildViaCodesAsync(ct)
                    : new Dictionary<string, object?>();

                var objectId = GetPropInt(props, "OBJECTID") ?? (auto.GetValueOrDefault("OBJECTID") as int?) ?? 1001;
                var tipoVia = FirstNonEmpty(GetPropString(props, "TipoVia"), "Calle")!;
                var nombre = FirstNonEmpty(GetPropString(props, "Nombre"), auto.GetValueOrDefault("Nombre")?.ToString(), $"{tipoVia} {objectId}")!;
                var osmId = FirstNonEmpty(GetPropString(props, "OSMID"), $"v-{objectId}")!;

                var entity = new Via
                {
                    OBJECTID = objectId,
                    Nombre = nombre,
                    TipoVia = tipoVia,
                    OSMID = osmId,
                    Geom = geom
                };
                context.Vias.Add(entity);
                await context.SaveChangesAsync(ct);
                createdId = entity.IdVia;

                // Actualizar caché del grafo vial Dijkstra para ruteo inmediato
                _ = Task.Run(() => routingService.ObtenerGrafoAsync(forzarRecarga: true));
                break;
            }

            default:
                throw new KeyNotFoundException("Capa no reconocida.");
        }

        await BroadcastUpdateAsync(layer, createdId);
        var feature = await geoData.GetByIdAsync(layer, createdId, ct);
        return new
        {
            success = true,
            layer,
            id = createdId,
            extraCodigoId,
            feature
        };
    }

    public async Task<object?> UpdateFeatureAsync(string rawLayer, int id, UpdateVectorRequest req, CancellationToken ct)
    {
        var layer = NormalizeLayerKey(rawLayer);
        var props = req.Properties ?? new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        Geometry? newGeom = null;
        if (!string.IsNullOrWhiteSpace(req.CoordinatesJson) || !string.IsNullOrWhiteSpace(req.Wkt))
        {
            var defaultType = layer switch
            {
                "manzanas" or "lotes" => "Polygon",
                "vias" => "LineString",
                _ => "Point"
            };
            newGeom = ParseGeometry(req.GeometryType ?? defaultType, req.CoordinatesJson, req.Wkt);
        }

        switch (layer)
        {
            case "manzanas":
            {
                var entity = await context.Manzanas.FirstOrDefaultAsync(m => m.IdManzana == id, ct);
                if (entity == null) return null;

                if (HasProp(props, "UV")) entity.UV = GetPropString(props, "UV");
                if (HasProp(props, "MZA")) entity.MZA = GetPropString(props, "MZA");
                if (HasProp(props, "UV_MZA")) entity.UV_MZA = GetPropString(props, "UV_MZA");
                else if (HasProp(props, "UV") || HasProp(props, "MZA"))
                    entity.UV_MZA = $"{entity.UV}-{entity.MZA}";
                if (HasProp(props, "IdOrigen")) entity.IdOrigen = GetPropInt(props, "IdOrigen") ?? entity.IdOrigen;
                if (newGeom != null) entity.Geom = newGeom;

                await context.SaveChangesAsync(ct);
                break;
            }

            case "lotes":
            {
                var entity = await context.Lotes.FirstOrDefaultAsync(l => l.IdLote == id, ct);
                if (entity == null) return null;

                if (HasProp(props, "NroLote")) entity.NroLote = GetPropString(props, "NroLote");
                if (HasProp(props, "IdOrigen")) entity.IdOrigen = GetPropInt(props, "IdOrigen") ?? entity.IdOrigen;
                if (newGeom != null) entity.Geom = newGeom;

                if (HasProp(props, "IdManzana"))
                {
                    var mzaId = GetPropInt(props, "IdManzana");
                    if (mzaId.HasValue && await context.Manzanas.AnyAsync(m => m.IdManzana == mzaId.Value, ct))
                        entity.IdManzana = mzaId;
                }
                else if (newGeom != null && req.RecalcularRelacionEspacial)
                {
                    var parentMza = await context.Manzanas
                        .Where(m => m.Geom != null && m.Geom.Intersects(newGeom))
                        .Select(m => (int?)m.IdManzana)
                        .FirstOrDefaultAsync(ct);
                    if (parentMza.HasValue) entity.IdManzana = parentMza;
                }

                await context.SaveChangesAsync(ct);
                break;
            }

            case "codigosfijos":
            {
                var entity = await context.CodigosFijos.FirstOrDefaultAsync(c => c.IdCodigo == id, ct);
                if (entity == null) return null;

                if (HasProp(props, "Nombre") || HasProp(props, "Titular"))
                    entity.Nombre = FirstNonEmpty(GetPropString(props, "Nombre"), GetPropString(props, "Titular"), entity.Nombre);
                if (HasProp(props, "CodFijo")) entity.CodFijo = GetPropInt(props, "CodFijo") ?? entity.CodFijo;
                if (HasProp(props, "CodF_SQL")) entity.CodF_SQL = GetPropInt(props, "CodF_SQL") ?? entity.CodF_SQL;
                if (HasProp(props, "CodF_SIG")) entity.CodF_SIG = GetPropString(props, "CodF_SIG") ?? entity.CodF_SIG;
                if (HasProp(props, "Estado"))
                {
                    var est = GetPropInt(props, "Estado");
                    if (est.HasValue)
                    {
                        entity.Estado = (byte)Math.Clamp(est.Value, 0, 255);
                        entity.FechaCambioEstado = DateTime.UtcNow;
                    }
                }
                if (HasProp(props, "EstadoVerificado"))
                    entity.EstadoVerificado = GetPropBool(props, "EstadoVerificado") ?? entity.EstadoVerificado;

                if (newGeom != null)
                {
                    var pt = newGeom as Point ?? newGeom.InteriorPoint;
                    pt.SRID = 4326;
                    entity.Geom = pt;
                    entity.Longitud = Math.Round(pt.X, 7);
                    entity.Latitud = Math.Round(pt.Y, 7);

                    if (req.RecalcularRelacionEspacial)
                    {
                        var parentLote = await context.Lotes
                            .Where(l => l.Geom != null && l.Geom.Intersects(pt))
                            .Select(l => (int?)l.IdLote)
                            .FirstOrDefaultAsync(ct);
                        if (parentLote.HasValue) entity.IdLote = parentLote;
                    }
                }
                else if (HasProp(props, "IdLote"))
                {
                    var idLt = GetPropInt(props, "IdLote");
                    if (idLt.HasValue && await context.Lotes.AnyAsync(l => l.IdLote == idLt.Value, ct))
                        entity.IdLote = idLt;
                }

                await context.SaveChangesAsync(ct);
                break;
            }

            case "vias":
            {
                var entity = await context.Vias.FirstOrDefaultAsync(v => v.IdVia == id, ct);
                if (entity == null) return null;

                if (HasProp(props, "Nombre")) entity.Nombre = GetPropString(props, "Nombre");
                if (HasProp(props, "TipoVia")) entity.TipoVia = GetPropString(props, "TipoVia");
                if (HasProp(props, "OSMID")) entity.OSMID = GetPropString(props, "OSMID");
                if (HasProp(props, "OBJECTID")) entity.OBJECTID = GetPropInt(props, "OBJECTID") ?? entity.OBJECTID;
                if (newGeom != null) entity.Geom = newGeom;

                await context.SaveChangesAsync(ct);
                _ = Task.Run(() => routingService.ObtenerGrafoAsync(forzarRecarga: true));
                break;
            }

            default:
                throw new KeyNotFoundException("Capa no reconocida.");
        }

        await BroadcastUpdateAsync(layer, id);
        var updatedFeature = await geoData.GetByIdAsync(layer, id, ct);
        return new { success = true, layer, id, feature = updatedFeature };
    }

    public async Task<bool> DeleteFeatureAsync(string rawLayer, int id, CancellationToken ct)
    {
        var layer = NormalizeLayerKey(rawLayer);
        switch (layer)
        {
            case "manzanas":
            {
                var entity = await context.Manzanas.FirstOrDefaultAsync(m => m.IdManzana == id, ct);
                if (entity == null) return false;

                await context.Lotes.Where(l => l.IdManzana == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(l => l.IdManzana, (int?)null), ct);

                context.Manzanas.Remove(entity);
                await context.SaveChangesAsync(ct);
                break;
            }
            case "lotes":
            {
                var entity = await context.Lotes.FirstOrDefaultAsync(l => l.IdLote == id, ct);
                if (entity == null) return false;

                await context.CodigosFijos.Where(c => c.IdLote == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.IdLote, (int?)null), ct);
                await context.PuntosRutaTrabajo.Where(p => p.IdLote == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.IdLote, (int?)null), ct);

                context.Lotes.Remove(entity);
                await context.SaveChangesAsync(ct);
                break;
            }
            case "codigosfijos":
            {
                var entity = await context.CodigosFijos.FirstOrDefaultAsync(c => c.IdCodigo == id, ct);
                if (entity == null) return false;

                await context.PuntosRutaTrabajo.Where(p => p.IdCodigoFijo == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.IdCodigoFijo, (int?)null), ct);

                context.CodigosFijos.Remove(entity);
                await context.SaveChangesAsync(ct);
                break;
            }
            case "vias":
            {
                var entity = await context.Vias.FirstOrDefaultAsync(v => v.IdVia == id, ct);
                if (entity == null) return false;

                context.Vias.Remove(entity);
                await context.SaveChangesAsync(ct);
                _ = Task.Run(() => routingService.ObtenerGrafoAsync(forzarRecarga: true));
                break;
            }
            default:
                throw new KeyNotFoundException("Capa no reconocida.");
        }

        await BroadcastUpdateAsync(layer, id);
        return true;
    }

    public async Task<object> DeleteInBboxAsync(DeleteBboxRequest req, CancellationToken ct)
    {
        var minX = Math.Min(req.MinLon, req.MaxLon);
        var maxX = Math.Max(req.MinLon, req.MaxLon);
        var minY = Math.Min(req.MinLat, req.MaxLat);
        var maxY = Math.Max(req.MinLat, req.MaxLat);

        if (maxX - minX <= 0.00001 || maxY - minY <= 0.00001)
            throw new InvalidOperationException("El recuadro seleccionado es demasiado pequeño.");

        var ring = GeomFactory.CreateLinearRing(
        [
            new Coordinate(minX, minY),
            new Coordinate(maxX, minY),
            new Coordinate(maxX, maxY),
            new Coordinate(minX, maxY),
            new Coordinate(minX, minY)
        ]);
        var bboxPoly = NormalizeForSqlGeography(GeomFactory.CreatePolygon(ring));

        var layers = (req.Layers is { Count: > 0 } ? req.Layers : ["codigosfijos", "lotes", "vias", "manzanas"])
            .Select(NormalizeLayerKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var deleted = new Dictionary<string, int>
        {
            ["codigosfijos"] = 0,
            ["lotes"] = 0,
            ["vias"] = 0,
            ["manzanas"] = 0
        };

        if (layers.Contains("codigosfijos"))
        {
            var q = context.CodigosFijos.Where(c => c.Geom != null && c.Geom.Intersects(bboxPoly));
            if (req.SoloGenerados) q = q.Where(c => c.CodF_SQL != null && c.CodF_SQL == c.CodFijo);
            var ids = await q.Select(c => c.IdCodigo).ToListAsync(ct);
            if (ids.Count > 0)
            {
                await context.PuntosRutaTrabajo.Where(p => p.IdCodigoFijo != null && ids.Contains(p.IdCodigoFijo.Value))
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.IdCodigoFijo, (int?)null), ct);
                deleted["codigosfijos"] = await context.CodigosFijos.Where(c => ids.Contains(c.IdCodigo)).ExecuteDeleteAsync(ct);
            }
        }

        if (layers.Contains("lotes"))
        {
            var q = context.Lotes.Where(l => l.Geom != null && l.Geom.Intersects(bboxPoly));
            if (req.SoloGenerados) q = q.Where(l => l.IdOrigen >= 80000);
            var ids = await q.Select(l => l.IdLote).ToListAsync(ct);
            if (ids.Count > 0)
            {
                await context.CodigosFijos.Where(c => c.IdLote != null && ids.Contains(c.IdLote.Value))
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.IdLote, (int?)null), ct);
                await context.PuntosRutaTrabajo.Where(p => p.IdLote != null && ids.Contains(p.IdLote.Value))
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.IdLote, (int?)null), ct);
                deleted["lotes"] = await context.Lotes.Where(l => ids.Contains(l.IdLote)).ExecuteDeleteAsync(ct);
            }
        }

        if (layers.Contains("vias"))
        {
            var q = context.Vias.Where(v => v.Geom != null && v.Geom.Intersects(bboxPoly));
            if (req.SoloGenerados) q = q.Where(v => v.OSMID != null && v.OSMID.StartsWith("v-"));
            var ids = await q.Select(v => v.IdVia).ToListAsync(ct);
            if (ids.Count > 0)
            {
                deleted["vias"] = await context.Vias.Where(v => ids.Contains(v.IdVia)).ExecuteDeleteAsync(ct);
                _ = Task.Run(() => routingService.ObtenerGrafoAsync(forzarRecarga: true));
            }
        }

        if (layers.Contains("manzanas"))
        {
            var q = context.Manzanas.Where(m => m.Geom != null && m.Geom.Intersects(bboxPoly));
            if (req.SoloGenerados) q = q.Where(m => m.IdOrigen >= 9000);
            var ids = await q.Select(m => m.IdManzana).ToListAsync(ct);
            if (ids.Count > 0)
            {
                await context.Lotes.Where(l => l.IdManzana != null && ids.Contains(l.IdManzana.Value))
                    .ExecuteUpdateAsync(s => s.SetProperty(l => l.IdManzana, (int?)null), ct);
                deleted["manzanas"] = await context.Manzanas.Where(m => ids.Contains(m.IdManzana)).ExecuteDeleteAsync(ct);
            }
        }

        await BroadcastUpdateAsync("all", 0);
        return new
        {
            success = true,
            totalEliminados = deleted.Values.Sum(),
            detalle = deleted
        };
    }

    public async Task<object> SubdividirManzanaAsync(int idManzana, SubdividirManzanaRequest req, CancellationToken ct)
    {
        var manzana = await context.Manzanas.FirstOrDefaultAsync(m => m.IdManzana == idManzana && m.Geom != null, ct)
            ?? throw new KeyNotFoundException($"No se encontró la Manzana #{idManzana}.");

        var targetCount = Math.Clamp(req.CantidadObjetivo, 2, 40);
        var env = manzana.Geom!.EnvelopeInternal;
        var width = env.MaxX - env.MinX;
        var height = env.MaxY - env.MinY;
        if (width <= 1e-6 || height <= 1e-6)
            throw new InvalidOperationException("La geometría de la manzana es demasiado pequeña para subdividir.");

        // Determinar filas x columnas proporcionales a la relación de aspecto de la manzana
        var aspect = width / height;
        var cols = Math.Max(1, (int)Math.Round(Math.Sqrt(targetCount * aspect)));
        var rows = Math.Max(1, (int)Math.Ceiling((double)targetCount / cols));

        var existingLotNums = await context.Lotes
            .Where(l => l.IdManzana == idManzana && l.NroLote != null)
            .Select(l => l.NroLote!)
            .ToListAsync(ct);

        var nextLotNum = existingLotNums
            .Select(s => ExtractFirstInt(s, 0))
            .DefaultIfEmpty(0)
            .Max() + 1;

        var maxCodFijo = await context.CodigosFijos.MaxAsync(c => (int?)c.CodFijo, ct) ?? 60000;
        var nextCodFijo = Math.Max(maxCodFijo, 8252) + 1;
        var uv = string.IsNullOrWhiteSpace(manzana.UV) ? "105" : manzana.UV.Trim();
        var mza = string.IsNullOrWhiteSpace(manzana.MZA) ? "01" : manzana.MZA.Trim();

        var cellDx = width / cols;
        var cellDy = height / rows;
        var minCellArea = (cellDx * cellDy) * 0.20;

        var mzaPlanar = manzana.Geom.Copy();
        if (!mzaPlanar.IsValid) mzaPlanar = mzaPlanar.Buffer(0);

        var nuevosLotes = new List<Lote>();
        var puntosAgua = new List<(Lote Lote, Point Punto, string NroLote)>();

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                var x0 = env.MinX + c * cellDx;
                var x1 = x0 + cellDx;
                var y0 = env.MinY + r * cellDy;
                var y1 = y0 + cellDy;

                var cellRing = GeomFactory.CreateLinearRing(
                [
                    new Coordinate(x0, y0),
                    new Coordinate(x1, y0),
                    new Coordinate(x1, y1),
                    new Coordinate(x0, y1),
                    new Coordinate(x0, y0)
                ]);
                var cellPoly = GeomFactory.CreatePolygon(cellRing);
                cellPoly.SRID = 4326;

                Geometry clipped;
                try
                {
                    clipped = mzaPlanar.Intersection(cellPoly);
                }
                catch
                {
                    continue;
                }

                Polygon? bestPoly = clipped switch
                {
                    Polygon p => p,
                    MultiPolygon mp => mp.Geometries.OfType<Polygon>().OrderByDescending(p => p.Area).FirstOrDefault(),
                    GeometryCollection gc => gc.Geometries.OfType<Polygon>().OrderByDescending(p => p.Area).FirstOrDefault(),
                    _ => null
                };

                if (bestPoly == null || bestPoly.IsEmpty || bestPoly.Area < minCellArea)
                    continue;

                var normalizedPoly = NormalizeForSqlGeography(bestPoly);
                var nroStr = nextLotNum.ToString("D2", CultureInfo.InvariantCulture);

                var lote = new Lote
                {
                    IdManzana = manzana.IdManzana,
                    NroLote = nroStr,
                    IdOrigen = 80000 + nextLotNum,
                    Geom = normalizedPoly
                };
                nuevosLotes.Add(lote);

                if (req.CrearConexionesAgua)
                {
                    var interior = normalizedPoly.InteriorPoint;
                    var pt = GeomFactory.CreatePoint(new Coordinate(interior.X, interior.Y));
                    pt.SRID = 4326;
                    puntosAgua.Add((lote, pt, nroStr));
                }

                nextLotNum++;
            }
        }

        if (nuevosLotes.Count == 0)
            throw new InvalidOperationException("No fue posible generar lotes válidos dentro del polígono de la manzana.");

        context.Lotes.AddRange(nuevosLotes);
        await context.SaveChangesAsync(ct);

        int creadosAgua = 0;
        if (req.CrearConexionesAgua && puntosAgua.Count > 0)
        {
            var rng = new Random();
            var nuevosCodigos = new List<CodigoFijo>();
            foreach (var item in puntosAgua)
            {
                var nombre = $"{DefaultFirstNames[rng.Next(DefaultFirstNames.Length)]} {DefaultLastNames[rng.Next(DefaultLastNames.Length)]} {DefaultLastNames[rng.Next(DefaultLastNames.Length)]}";
                nuevosCodigos.Add(new CodigoFijo
                {
                    IdLote = item.Lote.IdLote,
                    CodFijo = nextCodFijo,
                    CodF_SQL = nextCodFijo,
                    CodF_SIG = $"{uv}-{mza}-{item.NroLote}",
                    Nombre = nombre,
                    Estado = req.EstadoInicialAgua,
                    EstadoVerificado = true,
                    FechaCambioEstado = DateTime.UtcNow,
                    Longitud = Math.Round(item.Punto.X, 7),
                    Latitud = Math.Round(item.Punto.Y, 7),
                    Geom = item.Punto
                });
                nextCodFijo++;
            }
            context.CodigosFijos.AddRange(nuevosCodigos);
            await context.SaveChangesAsync(ct);
            creadosAgua = nuevosCodigos.Count;
        }

        await BroadcastUpdateAsync("lotes", idManzana);
        return new
        {
            success = true,
            idManzana,
            lotesCreados = nuevosLotes.Count,
            conexionesAguaCreadas = creadosAgua,
            mensaje = $"Se generaron {nuevosLotes.Count} lotes regulares y {creadosAgua} suministros de agua en la Manzana UV {uv} · MZA {mza}."
        };
    }

    public async Task<object> VincularRelacionesEspacialesAsync(CancellationToken ct)
    {
        var lotesVinculados = await context.Database.ExecuteSqlRawAsync(
            "UPDATE l SET l.IdManzana = m.IdManzana FROM dbo.Lotes l JOIN dbo.Manzanas m ON l.Geom.STIntersects(m.Geom) = 1 WHERE l.IdManzana IS NULL AND l.Geom IS NOT NULL AND m.Geom IS NOT NULL;",
            ct);

        var codigosVinculados = await context.Database.ExecuteSqlRawAsync(
            "UPDATE c SET c.IdLote = l.IdLote FROM dbo.CodigosFijos c JOIN dbo.Lotes l ON c.Geom.STIntersects(l.Geom) = 1 WHERE c.IdLote IS NULL AND c.Geom IS NOT NULL AND l.Geom IS NOT NULL;",
            ct);

        await BroadcastUpdateAsync("all", 0);
        return new
        {
            success = true,
            lotesVinculados,
            codigosVinculados,
            mensaje = $"Vinculación espacial completada: {lotesVinculados} lotes y {codigosVinculados} suministros vinculados."
        };
    }

    public async Task<string> GenerarSqlMigracionAsync(bool soloGenerados, CancellationToken ct)
    {
        var wktWriter = new WKTWriter();
        var sb = new StringBuilder();
        sb.AppendLine("-- ================================================================");
        sb.AppendLine("-- Exportación de capas SIG (Vector Studio Web - Arquis Visor)");
        sb.AppendLine($"-- Fecha   : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"-- Alcance : {(soloGenerados ? "Solo vectores generados/editados en Vector Studio" : "Todas las entidades")}");
        sb.AppendLine("-- Idempotente: verifica NOT EXISTS por geometría/código antes de insertar.");
        sb.AppendLine("-- ================================================================");
        sb.AppendLine("SET NOCOUNT ON;");
        sb.AppendLine("SET XACT_ABORT ON;");
        sb.AppendLine("SET QUOTED_IDENTIFIER ON;");
        sb.AppendLine("SET ANSI_NULLS ON;");
        sb.AppendLine("BEGIN TRANSACTION;");
        sb.AppendLine();

        // 1. Manzanas
        var qM = context.Manzanas.Where(m => m.Geom != null);
        if (soloGenerados) qM = qM.Where(m => m.IdOrigen >= 9000);
        var manzanas = await qM.OrderBy(m => m.IdManzana).ToListAsync(ct);
        sb.AppendLine($"-- ===== manzanas: {manzanas.Count} filas =====");
        foreach (var m in manzanas)
        {
            var wkt = EscapeSql(wktWriter.Write(m.Geom!));
            sb.AppendLine($"""
                IF NOT EXISTS (SELECT 1 FROM dbo.Manzanas t WHERE t.Geom.STEquals(geography::STGeomFromText(N'{wkt}', 4326).MakeValid()) = 1)
                INSERT INTO dbo.Manzanas (IdOrigen, UV_MZA, UV, MZA, Geom)
                VALUES ({SqlInt(m.IdOrigen)}, {SqlStr(m.UV_MZA)}, {SqlStr(m.UV)}, {SqlStr(m.MZA)},
                        (SELECT CASE WHEN g.EnvelopeAngle() > 90 THEN g.ReorientObject() ELSE g END FROM (SELECT geography::STGeomFromText(N'{wkt}', 4326).MakeValid() AS g) x));
                """);
        }
        sb.AppendLine();

        // 2. Lotes
        var qL = context.Lotes.Where(l => l.Geom != null);
        if (soloGenerados) qL = qL.Where(l => l.IdOrigen >= 80000);
        var lotes = await qL.OrderBy(l => l.IdLote).ToListAsync(ct);
        sb.AppendLine($"-- ===== lotes: {lotes.Count} filas =====");
        foreach (var l in lotes)
        {
            var wkt = EscapeSql(wktWriter.Write(l.Geom!));
            var gExpr = $"(SELECT CASE WHEN g.EnvelopeAngle() > 90 THEN g.ReorientObject() ELSE g END FROM (SELECT geography::STGeomFromText(N'{wkt}', 4326).MakeValid() AS g) x)";
            sb.AppendLine($"""
                IF NOT EXISTS (SELECT 1 FROM dbo.Lotes t WHERE t.Geom.STEquals({gExpr}) = 1)
                INSERT INTO dbo.Lotes (IdOrigen, NroLote, IdManzana, Geom)
                VALUES ({SqlInt(l.IdOrigen)}, {SqlStr(l.NroLote)}, (SELECT TOP 1 m.IdManzana FROM dbo.Manzanas m WHERE m.Geom.STIntersects({gExpr}) = 1), {gExpr});
                """);
        }
        sb.AppendLine();

        // 3. Vías
        var qV = context.Vias.Where(v => v.Geom != null);
        if (soloGenerados) qV = qV.Where(v => v.OSMID != null && v.OSMID.StartsWith("v-"));
        var vias = await qV.OrderBy(v => v.IdVia).ToListAsync(ct);
        sb.AppendLine($"-- ===== vias: {vias.Count} filas =====");
        foreach (var v in vias)
        {
            var wkt = EscapeSql(wktWriter.Write(v.Geom!));
            var gExpr = $"geography::STGeomFromText(N'{wkt}', 4326).MakeValid()";
            sb.AppendLine($"""
                IF NOT EXISTS (SELECT 1 FROM dbo.Vias t WHERE t.Geom.STEquals({gExpr}) = 1)
                INSERT INTO dbo.Vias (OBJECTID, Nombre, TipoVia, OSMID, Geom)
                VALUES ({SqlInt(v.OBJECTID)}, {SqlStr(v.Nombre)}, {SqlStr(v.TipoVia)}, {SqlStr(v.OSMID)}, {gExpr});
                """);
        }
        sb.AppendLine();

        // 4. Códigos Fijos
        var qC = context.CodigosFijos.Where(c => c.Geom != null);
        if (soloGenerados) qC = qC.Where(c => c.CodF_SQL != null && c.CodF_SQL == c.CodFijo);
        var codigos = await qC.OrderBy(c => c.IdCodigo).ToListAsync(ct);
        sb.AppendLine($"-- ===== codigosfijos: {codigos.Count} filas =====");
        foreach (var c in codigos)
        {
            var wkt = EscapeSql(wktWriter.Write(c.Geom!));
            var gExpr = $"geography::STGeomFromText(N'{wkt}', 4326).MakeValid()";
            var lon = (c.Longitud ?? c.Geom!.Coordinate.X).ToString("F7", CultureInfo.InvariantCulture);
            var lat = (c.Latitud ?? c.Geom!.Coordinate.Y).ToString("F7", CultureInfo.InvariantCulture);
            var verif = c.EstadoVerificado ? 1 : 0;
            sb.AppendLine($"""
                IF NOT EXISTS (SELECT 1 FROM dbo.CodigosFijos t WHERE (t.CodFijo = {SqlInt(c.CodFijo)} AND ISNULL(t.CodF_SIG, N'') = ISNULL({SqlStr(c.CodF_SIG)}, N'')) OR t.Geom.STEquals({gExpr}) = 1)
                INSERT INTO dbo.CodigosFijos (CodF_SQL, CodF_SIG, CodFijo, Nombre, Estado, EstadoVerificado, FechaCambioEstado, IdLote, Longitud, Latitud, Geom)
                VALUES ({SqlInt(c.CodF_SQL)}, {SqlStr(c.CodF_SIG)}, {SqlInt(c.CodFijo)}, {SqlStr(c.Nombre)}, {c.Estado}, {verif}, SYSUTCDATETIME(),
                        (SELECT TOP 1 l.IdLote FROM dbo.Lotes l WHERE l.Geom.STIntersects({gExpr}) = 1), {lon}, {lat}, {gExpr});
                """);
        }

        var total = manzanas.Count + lotes.Count + vias.Count + codigos.Count;
        sb.AppendLine();
        sb.AppendLine("COMMIT TRANSACTION;");
        sb.AppendLine($"PRINT 'Exportacion Vector Studio aplicada: {total} registros procesados.';");
        sb.AppendLine("GO");
        return sb.ToString();
    }

    // ── Helpers de Codificación Catastral Jerárquica ─────────────────────────────

    private async Task<Dictionary<string, object?>> BuildManzanaCodesAsync(Geometry? geom, string? uvHint, CancellationToken ct)
    {
        string uv = !string.IsNullOrWhiteSpace(uvHint) ? uvHint.Trim() : "105";
        if (string.IsNullOrWhiteSpace(uvHint) && geom != null)
        {
            var pt = geom.InteriorPoint;
            pt.SRID = 4326;
            var nearestUv = await context.Manzanas
                .Where(m => m.Geom != null && m.UV != null && m.UV != "")
                .OrderBy(m => m.Geom!.Distance(pt))
                .Select(m => m.UV)
                .FirstOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(nearestUv))
                uv = nearestUv.Trim();
        }

        var existingMzas = await context.Manzanas
            .Where(m => m.UV == uv && m.MZA != null)
            .Select(m => m.MZA!)
            .ToListAsync(ct);

        var nextNum = existingMzas.Select(s => ExtractFirstInt(s, 0)).DefaultIfEmpty(0).Max() + 1;
        var mzaCode = nextNum.ToString("D3", CultureInfo.InvariantCulture);
        var uvMza = $"{uv}-{mzaCode}";

        return new Dictionary<string, object?>
        {
            ["UV"] = uv,
            ["MZA"] = mzaCode,
            ["UV_MZA"] = uvMza,
            ["IdOrigen"] = 9000 + nextNum
        };
    }

    private async Task<Dictionary<string, object?>> BuildLoteCodesAsync(Geometry? geom, CancellationToken ct)
    {
        Manzana? parentMza = null;
        if (geom != null)
        {
            var probe = geom.InteriorPoint;
            probe.SRID = 4326;
            parentMza = await context.Manzanas
                .Where(m => m.Geom != null && (m.Geom.Intersects(probe) || m.Geom.Intersects(geom)))
                .FirstOrDefaultAsync(ct);
        }

        int nextLot = 1;
        if (parentMza != null)
        {
            var nums = await context.Lotes
                .Where(l => l.IdManzana == parentMza.IdManzana && l.NroLote != null)
                .Select(l => l.NroLote!)
                .ToListAsync(ct);
            nextLot = nums.Select(s => ExtractFirstInt(s, 0)).DefaultIfEmpty(0).Max() + 1;
        }

        var nroLote = nextLot.ToString("D2", CultureInfo.InvariantCulture);
        return new Dictionary<string, object?>
        {
            ["NroLote"] = nroLote,
            ["IdManzana"] = parentMza?.IdManzana,
            ["UV"] = parentMza?.UV ?? "105",
            ["MZA"] = parentMza?.MZA ?? "01",
            ["UV_MZA"] = parentMza?.UV_MZA ?? "S/M",
            ["IdOrigen"] = 80000 + nextLot
        };
    }

    private async Task<Dictionary<string, object?>> BuildCodigoFijoCodesAsync(Geometry? geom, bool autoName, CancellationToken ct, int? forcedIdLote = null)
    {
        Lote? parentLote = null;
        Manzana? parentMza = null;
        Point? pt = geom != null ? (geom as Point ?? geom.InteriorPoint) : null;
        if (pt != null) pt.SRID = 4326;

        if (forcedIdLote.HasValue)
        {
            parentLote = await context.Lotes.Include(l => l.Manzana).FirstOrDefaultAsync(l => l.IdLote == forcedIdLote.Value, ct);
            parentMza = parentLote?.Manzana;
        }
        else if (pt != null)
        {
            parentLote = await context.Lotes
                .Include(l => l.Manzana)
                .Where(l => l.Geom != null && l.Geom.Intersects(pt))
                .FirstOrDefaultAsync(ct);
            parentMza = parentLote?.Manzana;

            if (parentMza == null)
            {
                parentMza = await context.Manzanas
                    .Where(m => m.Geom != null && m.Geom.Intersects(pt))
                    .FirstOrDefaultAsync(ct);
            }
        }

        var uv = !string.IsNullOrWhiteSpace(parentMza?.UV) ? parentMza!.UV!.Trim() : "105";
        var mza = !string.IsNullOrWhiteSpace(parentMza?.MZA) ? parentMza!.MZA!.Trim() : "01";
        var nroLote = !string.IsNullOrWhiteSpace(parentLote?.NroLote) ? parentLote!.NroLote!.Trim() : "01";

        var maxCod = await context.CodigosFijos.MaxAsync(c => (int?)c.CodFijo, ct) ?? 60000;
        var nextCod = Math.Max(maxCod, 1000) + 1;
        var codSig = $"{uv}-{mza}-{nroLote}";

        string? suggestedName = null;
        if (autoName)
        {
            var rng = new Random();
            suggestedName = $"{DefaultFirstNames[rng.Next(DefaultFirstNames.Length)]} {DefaultLastNames[rng.Next(DefaultLastNames.Length)]} {DefaultLastNames[rng.Next(DefaultLastNames.Length)]}";
        }

        return new Dictionary<string, object?>
        {
            ["CodFijo"] = nextCod,
            ["CodF_SQL"] = nextCod,
            ["CodF_SIG"] = codSig,
            ["IdLote"] = parentLote?.IdLote,
            ["NroLote"] = nroLote,
            ["UV"] = uv,
            ["MZA"] = mza,
            ["Nombre"] = suggestedName,
            ["Estado"] = 1,
            ["EstadoVerificado"] = true,
            ["Longitud"] = pt != null ? Math.Round(pt.X, 7) : null,
            ["Latitud"] = pt != null ? Math.Round(pt.Y, 7) : null
        };
    }

    private async Task<Dictionary<string, object?>> BuildViaCodesAsync(CancellationToken ct)
    {
        var maxOid = await context.Vias.MaxAsync(v => (int?)v.OBJECTID, ct) ?? 1000;
        var nextOid = maxOid + 1;
        return new Dictionary<string, object?>
        {
            ["OBJECTID"] = nextOid,
            ["OSMID"] = $"v-{nextOid}",
            ["TipoVia"] = "Calle",
            ["Nombre"] = $"Calle {nextOid}"
        };
    }

    // ── Helpers de Geometría y SQL Geography ─────────────────────────────────────

    private static Geometry? ParseGeometry(string geomType, string? coordinatesJson, string? wkt)
    {
        Geometry? geom = null;
        if (!string.IsNullOrWhiteSpace(wkt))
        {
            geom = new WKTReader(NtsGeometryServices.Instance).Read(wkt);
        }
        else if (!string.IsNullOrWhiteSpace(coordinatesJson))
        {
            using var doc = JsonDocument.Parse(coordinatesJson);
            var root = doc.RootElement;
            var typeNorm = geomType.Trim().ToLowerInvariant();

            if (typeNorm == "point")
            {
                var c = ParseCoord(root);
                geom = GeomFactory.CreatePoint(c);
            }
            else if (typeNorm == "linestring")
            {
                var coords = root.EnumerateArray().Select(ParseCoord).ToArray();
                if (coords.Length < 2)
                    throw new InvalidOperationException("Una línea requiere al menos 2 vértices.");
                geom = GeomFactory.CreateLineString(coords);
            }
            else if (typeNorm == "polygon")
            {
                // Acepta [[[lon,lat],...]] o [[lon,lat],...]
                JsonElement outerEl = root;
                if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 &&
                    root[0].ValueKind == JsonValueKind.Array && root[0].GetArrayLength() > 0 &&
                    root[0][0].ValueKind == JsonValueKind.Array)
                {
                    outerEl = root[0];
                }

                var coords = outerEl.EnumerateArray().Select(ParseCoord).ToList();
                if (coords.Count < 3)
                    throw new InvalidOperationException("Un polígono requiere al menos 3 vértices.");
                if (!coords[0].Equals2D(coords[^1]))
                    coords.Add(new Coordinate(coords[0].X, coords[0].Y));
                if (coords.Count < 4)
                    throw new InvalidOperationException("Un polígono cerrado requiere al menos 3 vértices distintos.");

                var ring = GeomFactory.CreateLinearRing(coords.ToArray());
                geom = GeomFactory.CreatePolygon(ring);
            }
        }

        return geom == null ? null : NormalizeForSqlGeography(geom);
    }

    private static Coordinate ParseCoord(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() < 2)
            throw new InvalidOperationException("Coordenada inválida: se esperaba [longitud, latitud].");
        var lon = el[0].GetDouble();
        var lat = el[1].GetDouble();
        if (!double.IsFinite(lon) || !double.IsFinite(lat) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180)
            throw new InvalidOperationException($"Coordenada fuera de rango WGS84: [{lon}, {lat}].");
        return new Coordinate(lon, lat);
    }

    private static Geometry NormalizeForSqlGeography(Geometry geom)
    {
        if (!geom.IsValid)
            geom = geom.Buffer(0);

        geom = OrientForGeography(geom);
        geom.SRID = 4326;
        return geom;
    }

    private static Geometry OrientForGeography(Geometry geom)
    {
        if (geom is Polygon poly)
        {
            if (poly.IsEmpty) return poly;
            var extCoords = poly.ExteriorRing.Coordinates;
            // SQL Server geography exige anillo exterior antihorario (CCW) y agujeros horarios (CW)
            var shell = Orientation.IsCCW(extCoords)
                ? GeomFactory.CreateLinearRing(extCoords)
                : GeomFactory.CreateLinearRing(extCoords.Reverse().ToArray());

            var holes = new LinearRing[poly.NumInteriorRings];
            for (int i = 0; i < poly.NumInteriorRings; i++)
            {
                var hCoords = poly.GetInteriorRingN(i).Coordinates;
                holes[i] = Orientation.IsCCW(hCoords)
                    ? GeomFactory.CreateLinearRing(hCoords.Reverse().ToArray())
                    : GeomFactory.CreateLinearRing(hCoords);
            }
            var fixedPoly = GeomFactory.CreatePolygon(shell, holes);
            fixedPoly.SRID = 4326;
            return fixedPoly;
        }

        if (geom is MultiPolygon mp)
        {
            var polys = mp.Geometries.OfType<Polygon>().Select(p => (Polygon)OrientForGeography(p)).ToArray();
            var fixedMp = GeomFactory.CreateMultiPolygon(polys);
            fixedMp.SRID = 4326;
            return fixedMp;
        }

        geom.SRID = 4326;
        return geom;
    }

    private async Task BroadcastUpdateAsync(string layer, int id)
    {
        try
        {
            await hubContext.Clients.All.SendAsync("ReceivePuntoActualizado", new { layer, id, timestamp = DateTime.UtcNow });
        }
        catch
        {
            // Ignorar si no hay clientes SignalR activos
        }
    }

    public static string NormalizeLayerKey(string? raw)
    {
        var k = (raw ?? "").Trim().ToLowerInvariant().Replace("-", "").Replace("_", "");
        return k switch
        {
            "manzana" or "manzanas" => "manzanas",
            "lote" or "lotes" => "lotes",
            "codigofijo" or "codigosfijos" or "suministro" or "suministros" => "codigosfijos",
            "via" or "vias" or "calle" or "calles" => "vias",
            _ => k
        };
    }

    private static bool HasProp(Dictionary<string, JsonElement> dict, string key) =>
        dict.Keys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

    private static JsonElement? FindProp(Dictionary<string, JsonElement> dict, string key)
    {
        foreach (var kv in dict)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }
        return null;
    }

    private static string? GetPropString(Dictionary<string, JsonElement> dict, string key)
    {
        var el = FindProp(dict, key);
        if (el == null) return null;
        return el.Value.ValueKind switch
        {
            JsonValueKind.String => el.Value.GetString()?.Trim(),
            JsonValueKind.Number => el.Value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => el.Value.GetRawText()
        };
    }

    private static int? GetPropInt(Dictionary<string, JsonElement> dict, string key)
    {
        var el = FindProp(dict, key);
        if (el == null) return null;
        if (el.Value.ValueKind == JsonValueKind.Number && el.Value.TryGetInt32(out var n)) return n;
        if (el.Value.ValueKind == JsonValueKind.String && int.TryParse(el.Value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    private static bool? GetPropBool(Dictionary<string, JsonElement> dict, string key)
    {
        var el = FindProp(dict, key);
        if (el == null) return null;
        if (el.Value.ValueKind == JsonValueKind.True) return true;
        if (el.Value.ValueKind == JsonValueKind.False) return false;
        if (el.Value.ValueKind == JsonValueKind.Number && el.Value.TryGetInt32(out var n)) return n != 0;
        if (el.Value.ValueKind == JsonValueKind.String)
        {
            var s = el.Value.GetString()?.Trim().ToLowerInvariant();
            if (s is "true" or "1" or "si" or "sí") return true;
            if (s is "false" or "0" or "no") return false;
        }
        return null;
    }

    private static string? FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();

    private static int ExtractFirstInt(string? text, int fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        var m = Regex.Match(text, @"\d+");
        return m.Success && int.TryParse(m.Value, out var n) ? n : fallback;
    }

    private static string EscapeSql(string s) => s.Replace("'", "''");
    private static string SqlStr(string? s) => string.IsNullOrWhiteSpace(s) ? "NULL" : $"N'{EscapeSql(s.Trim())}'";
    private static string SqlInt(int? n) => n.HasValue ? n.Value.ToString(CultureInfo.InvariantCulture) : "NULL";
}
