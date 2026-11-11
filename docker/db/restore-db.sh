#!/bin/bash
set -e

DB_HOST="${DB_HOST:-sql}"
SA_PASS="${MSSQL_SA_PASSWORD:-ArquisProd2026!}"

echo "=== Conectando a SQL Server en $DB_HOST:1433... ==="
for i in {1..60}; do
    if /opt/mssql-tools18/bin/sqlcmd -S "$DB_HOST,1433" -U sa -P "$SA_PASS" -C -Q "SELECT 1" > /dev/null 2>&1; then
        echo "=== SQL Server está listo y accesible ==="
        break
    fi
    echo "Esperando a SQL Server en $DB_HOST ($i/60)..."
    sleep 2
done

echo "=== Verificando existencia de la base de datos VisorDatosSIG... ==="
DB_EXISTS=$(/opt/mssql-tools18/bin/sqlcmd -S "$DB_HOST,1433" -U sa -P "$SA_PASS" -C -h -1 -Q "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.databases WHERE name = 'VisorDatosSIG'" | tr -d '[:space:]')

if [ "$DB_EXISTS" = "0" ] || [ -z "$DB_EXISTS" ]; then
    echo "=== Base de datos no encontrada. Restaurando VisorDatosSIG_Produccion.bak... ==="
    /opt/mssql-tools18/bin/sqlcmd -S "$DB_HOST,1433" -U sa -P "$SA_PASS" -C -Q "
        RESTORE DATABASE [VisorDatosSIG]
        FROM DISK = N'/var/opt/mssql/backup/VisorDatosSIG_Produccion.bak'
        WITH MOVE N'VisorDatosSIG' TO N'/var/opt/mssql/data/VisorDatosSIG.mdf',
             MOVE N'VisorDatosSIG_log' TO N'/var/opt/mssql/data/VisorDatosSIG_log.ldf',
             REPLACE, STATS = 10;
    "
    echo "=== VisorDatosSIG restaurada exitosamente con todos los datos catastrales y usuarios ==="
else
    echo "=== La base de datos VisorDatosSIG ya existe; se conservan sus datos ==="
fi

# Verificación de integridad de datos
echo "=== Verificando tablas y registros... ==="
/opt/mssql-tools18/bin/sqlcmd -S "$DB_HOST,1433" -U sa -P "$SA_PASS" -C -Q "
    USE VisorDatosSIG;
    SELECT 'Códigos Fijos' AS Entidad, COUNT(*) AS Total FROM dbo.CodigosFijos
    UNION ALL SELECT 'Lotes', COUNT(*) FROM dbo.Lotes
    UNION ALL SELECT 'Manzanas', COUNT(*) FROM dbo.Manzanas
    UNION ALL SELECT 'Vías', COUNT(*) FROM dbo.Vias
    UNION ALL SELECT 'Usuarios', COUNT(*) FROM dbo.Usuarios;
"

echo "=== Inicialización de datos de producción COMPLETADA con éxito ==="
