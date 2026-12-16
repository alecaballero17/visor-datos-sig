"""Exporta las capas SIG de la base configurada a un script .sql portable.

Pensado para llevar a produccion los datos generados con SIG Vector Studio
(o cualquier edicion hecha sobre las capas): el script resultante es
idempotente, recrea las geometrias como ``geography`` y vuelve a resolver las
relaciones ``IdManzana``/``IdLote`` por interseccion espacial, porque los ID
identity cambian entre bases.

Uso tipico:

    ::

        # En el equipo con la base de trabajo (aqui DB_SERVER=\\.\\SQLSERVER):
        set DB_SERVER=.\\SQLSERVER&& set DB_AUTH=windows&& arquis.cmd bd capas exportar

        # Copiar el .sql generado al servidor y aplicarlo:
        sudo ./arquis.sh bd scripts archivo-libre   (o sqlcmd -i archivo.sql)
"""
from __future__ import annotations

from datetime import datetime
from pathlib import Path

from cli.core import env, shell, sql, ui
from cli.core.paths import ARTIFACTS, asegurar

SEP = sql.SEP

# WHERE que identifica lo generado por SIG Vector Studio (firmas del generador):
#  - Manzanas:      IdOrigen = 9000 + nro. de manzana (la carga base deja IdOrigen = 0)
#  - Lotes:         IdOrigen = 80000 + correlativo
#  - CodigosFijos:  CodF_SQL = CodFijo (en la carga real CodF_SQL es otro correlativo)
#  - Vias:          OSMID = 'v-<n>' (las reales traen el id de OpenStreetMap)
FILTRO_GENERADOS = {
    "manzanas": "IdOrigen >= 9000",
    "lotes": "IdOrigen >= 80000",
    "vias": "OSMID LIKE 'v-%'",
    "codigosfijos": "CodF_SQL = CodFijo",
}

# (columna, tipo SQL para CAST(NULL AS ...), expresion SELECT)
CAPAS = [
    {
        "clave": "manzanas",
        "geom": "poly",
        "tabla": "dbo.Manzanas",
        "cols": [("IdOrigen", "int", "IdOrigen"),
                 ("UV_MZA", "nvarchar(200)", "UV_MZA"),
                 ("UV", "nvarchar(50)", "UV"),
                 ("MZA", "nvarchar(50)", "MZA")],
        "insert_cols": "IdOrigen, UV_MZA, UV, MZA, Geom",
        "val_cols": "s.IdOrigen, s.UV_MZA, s.UV, s.MZA",
        "dedup": "t.Geom.STEquals(s.G) = 1",
    },
    {
        "clave": "lotes",
        "geom": "poly",
        "tabla": "dbo.Lotes",
        "cols": [("IdOrigen", "int", "IdOrigen"),
                 ("NroLote", "nvarchar(50)", "NroLote")],
        "insert_cols": "IdOrigen, NroLote, IdManzana, Geom",
        "val_cols": "s.IdOrigen, s.NroLote, "
                    "(SELECT TOP 1 m.IdManzana FROM dbo.Manzanas m WHERE m.Geom.STIntersects(s.G) = 1)",
        "dedup": "t.Geom.STEquals(s.G) = 1",
    },
    {
        "clave": "vias",
        "geom": "simple",
        "tabla": "dbo.Vias",
        "cols": [("OBJECTID", "int", "OBJECTID"),
                 ("Nombre", "nvarchar(300)", "Nombre"),
                 ("TipoVia", "nvarchar(50)", "TipoVia"),
                 ("OSMID", "nvarchar(60)", "OSMID")],
        "insert_cols": "OBJECTID, Nombre, TipoVia, OSMID, Geom",
        "val_cols": "s.OBJECTID, s.Nombre, s.TipoVia, s.OSMID",
        "dedup": "t.Geom.STEquals(s.G) = 1",
    },
    {
        "clave": "codigosfijos",
        "geom": "simple",
        "tabla": "dbo.CodigosFijos",
        "cols": [("CodF_SQL", "int", "CodF_SQL"),
                 ("CodF_SIG", "nvarchar(100)", "CodF_SIG"),
                 ("CodFijo", "int", "CodFijo"),
                 ("Nombre", "nvarchar(300)", "Nombre"),
                 ("Estado", "tinyint", "CAST(Estado AS int)"),
                 ("EstadoVerificado", "bit", "CAST(EstadoVerificado AS int)")],
        "insert_cols": "CodF_SQL, CodF_SIG, CodFijo, Nombre, Estado, EstadoVerificado, "
                       "FechaCambioEstado, IdLote, Longitud, Latitud, Geom",
        "val_cols": "s.CodF_SQL, s.CodF_SIG, s.CodFijo, s.Nombre, s.Estado, s.EstadoVerificado, "
                    "SYSUTCDATETIME(), "
                    "(SELECT TOP 1 l.IdLote FROM dbo.Lotes l WHERE l.Geom.STIntersects(s.G) = 1), "
                    "s.G.Long, s.G.Lat",
        "dedup": "(t.CodFijo = s.CodFijo AND ISNULL(t.CodF_SIG, N'') = ISNULL(s.CodF_SIG, N'')) "
                 "OR t.Geom.STEquals(s.G) = 1",
    },
]

# Normalizacion de geometrias. Para POLIGONOS se usa el mismo truco que
# cli/modules/bd/capas/importar.py (MakeValid + STUnion con el punto inicial
# para orientar anillos + reorientar si la envolvente supera el hemisferio).
# OJO: ese truco densifica las lineas (anade vertices), asi que para
# LineString/Point basta geography::STGeomFromText + MakeValid.
_APPLY_GEOM_POLY = (
    "CROSS APPLY (SELECT geometry::STGeomFromText(v.Wkt, 4326).MakeValid() AS G0) g0 "
    "CROSS APPLY (SELECT geography::STGeomFromWKB(g0.G0.STUnion(g0.G0.STStartPoint()).STAsBinary(), 4326) AS G1) g1"
)
_EXPR_GEOM_POLY = "CASE WHEN g1.G1.EnvelopeAngle() > 90 THEN g1.G1.ReorientObject() ELSE g1.G1 END"
_APPLY_GEOM_SIMPLE = "CROSS APPLY (SELECT geography::STGeomFromText(v.Wkt, 4326).MakeValid() AS G) g"
_EXPR_GEOM_SIMPLE = "g.G"

LOTE_VALORES = 500


def _filas_largas(consulta: str, base: str | None = "__default__", cfg: dict | None = None) -> list[list[str | None]]:
    """Como sql.filas pero con -y 0 para no truncar la columna WKT."""
    cfg = cfg or env.cargar()
    if base == "__default__":
        base = cfg["DB_NAME"]
    q = "SET NOCOUNT ON; " + consulta
    # -y 0 evita truncar el WKT; es incompatible con -h -1, asi que el
    # encabezado y su linea de guiones se filtran manualmente.
    args = sql._args(base, cfg) + ["-Q", q, "-s", SEP, "-w", "65535", "-y", "0"]
    p = shell.run(args, capturar=True, silencioso=True, check=False)
    if p.returncode != 0:
        texto = ((p.stdout or "") + (p.stderr or "")).strip()
        raise ui.Fallo(sql._resumir_error(texto) or ("Error SQL:\n" + texto[-2000:]))
    lineas = [l for l in (p.stdout or "").splitlines() if l.strip()]
    # Con -y 0 este sqlcmd no imprime encabezado; si otra version si lo hace,
    # la linea de guiones la delata y se descarta junto con el encabezado.
    datos = lineas
    for i, l in enumerate(lineas):
        if l and set(l) <= set("-+ \t" + SEP):
            datos = lineas[i + 1:]
            break
    filas = []
    for linea in datos:
        filas.append([None if v.strip().upper() == "NULL" else v.strip() for v in linea.split(SEP)])
    return filas


def _literal(v, tipo: str) -> str:
    if v is None or (isinstance(v, str) and v.strip().upper() in ("", "NULL")):
        return f"CAST(NULL AS {tipo})"
    if tipo in ("int", "tinyint", "bit"):
        try:
            return str(int(float(str(v).strip())))
        except ValueError:
            return f"CAST(NULL AS {tipo})"
    return "N'" + str(v).replace("'", "''") + "'"


def generar_sql(capa: dict, filas: list[list[str | None]]) -> str:
    """Devuelve el T-SQL que inserta `filas` (ya traidas de la base origen)."""
    nombres = [c[0] for c in capa["cols"]] + ["Wkt"]
    valores_cols = ", ".join(nombres)
    sql_tipo = {c[0]: c[1] for c in capa["cols"]}

    if capa.get("geom") == "poly":
        apply_geom, expr_geom = _APPLY_GEOM_POLY, _EXPR_GEOM_POLY
    else:
        apply_geom, expr_geom = _APPLY_GEOM_SIMPLE, _EXPR_GEOM_SIMPLE

    lineas: list[str] = []
    for ini in range(0, len(filas), LOTE_VALORES):
        trozo = filas[ini:ini + LOTE_VALORES]
        valores = []
        for f in trozo:
            celdas = [_literal(f[i], sql_tipo[nombres[i]]) for i in range(len(capa["cols"]))]
            celdas.append(_literal(f[-1], "nvarchar(max)"))
            valores.append("  (" + ", ".join(celdas) + ")")
        lineas.append(
            f";WITH src AS (\n"
            f"  SELECT v.*, {expr_geom} AS G\n"
            f"  FROM (VALUES\n" + ",\n".join(valores) + f"\n"
            f"  ) AS v({valores_cols})\n"
            f"  {apply_geom}\n"
            f")\n"
            f"INSERT INTO {capa['tabla']} ({capa['insert_cols']})\n"
            f"SELECT {capa['val_cols']}, s.G\n"
            f"FROM src s\n"
            f"WHERE NOT EXISTS (SELECT 1 FROM {capa['tabla']} t WHERE {capa['dedup']});\n"
        )
    return "\n".join(lineas)



def _traer(capa: dict, filtro: str | None, cfg: dict | None = None) -> list[list[str | None]]:
    where = f"WHERE {filtro}" if filtro else ""
    select_cols = ", ".join(c[2] for c in capa["cols"]) + ", Geom.STAsText() AS Wkt"
    filas = _filas_largas(f"SELECT {select_cols} FROM {capa['tabla']} {where} ORDER BY 1", cfg=cfg)
    # La base local tiene algunas inserciones accidentales duplicadas (mismo
    # atributo y misma geometria); se exporta solo una copia de cada una.
    vistas, unicas = set(), []
    for f in filas:
        clave = tuple(f)
        if clave not in vistas:
            vistas.add(clave)
            unicas.append(f)
    return unicas


def construir_script(generados: bool = True, cfg: dict | None = None) -> tuple[str, dict[str, int], dict]:
    """Genera el contenido del .sql sin preguntas. Devuelve (sql, conteos, cfg)."""
    cfg = cfg or env.cargar()
    datos: dict[str, list[list[str | None]]] = {}
    conteos: dict[str, int] = {}
    for capa in CAPAS:
        f = FILTRO_GENERADOS[capa["clave"]] if generados else None
        filas_capa = _traer(capa, f, cfg)
        datos[capa["clave"]] = filas_capa
        conteos[capa["clave"]] = len(filas_capa)
    total = sum(conteos.values())

    ahora = datetime.now().strftime("%Y-%m-%d %H:%M")
    partes = [
        "-- ================================================================",
        "-- Exportacion de capas SIG (Manzanas, Lotes, Vias, CodigosFijos)",
        f"-- Origen : {cfg['DB_SERVER']} / {cfg['DB_NAME']}  ({ahora})",
        f"-- Alcance: {'solo datos generados' if generados else 'todas las filas'}",
        "-- Generado por: arquis bd capas exportar",
        "--",
        "-- Idempotente: cada INSERT verifica NOT EXISTS antes de insertar,",
        "-- asi se puede re-ejecutar sin duplicar. Los ID identity se omiten y",
        "-- IdManzana/IdLote se resuelven por interseccion espacial en destino.",
        "-- ================================================================",
        "SET NOCOUNT ON;",
        "SET XACT_ABORT ON;",
        "SET QUOTED_IDENTIFIER ON;",
        "SET ANSI_NULLS ON;",
        "BEGIN TRANSACTION;",
        "",
    ]
    for capa in CAPAS:
        filas_capa = datos.get(capa["clave"]) or []
        if not filas_capa:
            partes.append(f"-- {capa['clave']}: sin filas, se omite")
            continue
        partes.append(f"-- ===== {capa['clave']}: {len(filas_capa)} filas =====")
        partes.append(generar_sql(capa, filas_capa))
        partes.append("")
    partes += [
        "COMMIT TRANSACTION;",
        f"PRINT 'Exportacion aplicada: {total} filas procesadas.';",
        "GO",
        "",
    ]
    return "\n".join(partes), conteos, cfg


def generar_archivo(destino: Path, generados: bool = True, cfg: dict | None = None) -> tuple[Path, int]:
    """Genera el .sql en `destino` sin preguntas. Devuelve (ruta, total_filas).

    La usa la CLI interactiva y SIG Vector Studio (boton/auto-export).
    """
    sql_texto, conteos, cfg = construir_script(generados=generados, cfg=cfg)
    total = sum(conteos.values())
    if total == 0:
        raise ui.Fallo("No hay filas que exportar con ese criterio.")
    destino.parent.mkdir(parents=True, exist_ok=True)
    destino.write_text(sql_texto, encoding="utf-8-sig")
    return destino, total


def exportar() -> None:
    """Genera un .sql con las capas para aplicar en otro SQL Server."""
    ui.titulo("Exportar capas SIG a script SQL")
    if not sql.existe_base():
        raise ui.Fallo("La base configurada no existe. Revise .env (DB_SERVER / DB_NAME).")
    cfg = env.cargar()
    ui.info(f"Origen: {cfg['DB_SERVER']} -> {cfg['DB_NAME']}")

    alcance = ui.elegir(
        "Que datos exportar",
        ["Solo los generados por SIG Vector Studio (recomendado)",
         "Todas las filas de las 4 capas"],
    )
    generados = alcance == 0

    if not generados and not ui.confirmar(
            "Exportar TODAS las filas: el script hara dedup por geometria fila a fila "
            "(puede tardar varios minutos en la base destino). ¿Continuar?", True):
        return

    ui.seccion("Generando script...")
    sql_texto, conteos, _ = construir_script(generados=generados, cfg=cfg)
    total = sum(conteos.values())
    if total == 0:
        ui.warn("No hay filas que exportar con ese criterio.")
        return
    ui.tabla([[capa["clave"], conteos[capa["clave"]]] for capa in CAPAS],
             ["Capa", "Filas a exportar"])

    asegurar(ARTIFACTS)
    defecto = str(ARTIFACTS / f"capas-sig-{datetime.now():%Y%m%d-%H%M%S}.sql")
    destino = Path(ui.preguntar("Archivo .sql de salida", defecto))
    if destino.suffix.lower() != ".sql":
        destino = destino.with_suffix(".sql")
    destino.parent.mkdir(parents=True, exist_ok=True)
    destino.write_text(sql_texto, encoding="utf-8-sig")

    ui.ok(f"Script generado: {destino} ({destino.stat().st_size / 1024:.1f} KB, {total} filas)")
    ui.seccion("Como aplicarlo en produccion")
    ui.info("1. Copie el archivo .sql al servidor de produccion.")
    ui.info("2. En el servidor ejecute una de estas opciones:")
    ui.dim("   sudo ./arquis.sh bd scripts archivo-libre   (e indique la ruta del .sql)")
    ui.dim("   sqlcmd -S <servidor> -d <base> -i archivo.sql -f 65001")
    ui.info("3. Verifique: arquis bd capas stats  /  arquis bd capas vincular")
    ui.warn("Recomendado: respalde la base antes (arquis bd respaldos) y verifique "
            "que el .env del servidor apunte a la base correcta.")
