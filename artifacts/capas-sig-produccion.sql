-- ================================================================
-- Exportacion de capas SIG (Manzanas, Lotes, Vias, CodigosFijos)
-- Origen : .\SQLSERVER / VisorDatosSIG  (2026-12-16 14:32)
-- Alcance: solo datos generados
-- Generado por: arquis bd capas exportar
--
-- Idempotente: cada INSERT verifica NOT EXISTS antes de insertar,
-- asi se puede re-ejecutar sin duplicar. Los ID identity se omiten y
-- IdManzana/IdLote se resuelven por interseccion espacial en destino.
-- ================================================================
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
BEGIN TRANSACTION;

-- manzanas: sin filas, se omite
-- lotes: sin filas, se omite
-- vias: sin filas, se omite
-- ===== codigosfijos: 1 filas =====
;WITH src AS (
  SELECT v.*, g.G AS G
  FROM (VALUES
  (8252, N'105-01-01', 8252, N'Arias Yavari Portales', 1, 0, N'POINT (-63.192147 -17.7781361)')
  ) AS v(CodF_SQL, CodF_SIG, CodFijo, Nombre, Estado, EstadoVerificado, Wkt)
  CROSS APPLY (SELECT geography::STGeomFromText(v.Wkt, 4326).MakeValid() AS G) g
)
INSERT INTO dbo.CodigosFijos (CodF_SQL, CodF_SIG, CodFijo, Nombre, Estado, EstadoVerificado, FechaCambioEstado, IdLote, Longitud, Latitud, Geom)
SELECT s.CodF_SQL, s.CodF_SIG, s.CodFijo, s.Nombre, s.Estado, s.EstadoVerificado, SYSUTCDATETIME(), (SELECT TOP 1 l.IdLote FROM dbo.Lotes l WHERE l.Geom.STIntersects(s.G) = 1), s.G.Long, s.G.Lat, s.G
FROM src s
WHERE NOT EXISTS (SELECT 1 FROM dbo.CodigosFijos t WHERE (t.CodFijo = s.CodFijo AND ISNULL(t.CodF_SIG, N'') = ISNULL(s.CodF_SIG, N'')) OR t.Geom.STEquals(s.G) = 1);


COMMIT TRANSACTION;
PRINT 'Exportacion aplicada: 1 filas procesadas.';
GO
