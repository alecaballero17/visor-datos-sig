const http = require('http');
const https = require('https');

async function testEndpoint(name, url, options = {}) {
    const isHttps = url.startsWith('https');
    const client = isHttps ? https : http;

    return new Promise((resolve) => {
        const start = Date.now();
        const req = client.request(url, options, (res) => {
            let data = '';
            res.on('data', chunk => data += chunk);
            res.on('end', () => {
                const duration = Date.now() - start;
                let parsed = null;
                try { parsed = JSON.parse(data); } catch(e) {}
                const cookies = res.headers['set-cookie'];
                resolve({
                    name,
                    status: res.statusCode,
                    duration,
                    ok: res.statusCode >= 200 && res.statusCode < 300,
                    data: parsed || (data ? data.substring(0, 150) : ''),
                    cookies
                });
            });
        });

        req.on('error', (err) => {
            resolve({
                name,
                status: 'ERR',
                duration: Date.now() - start,
                ok: false,
                error: err.message
            });
        });

        if (options.body) {
            req.write(typeof options.body === 'string' ? options.body : JSON.stringify(options.body));
        }
        req.end();
    });
}

async function runAudit(targetBase) {
    console.log(`\n======================================================`);
    console.log(` AUDITANDO BACKEND: ${targetBase}`);
    console.log(`======================================================\n`);

    const results = [];

    // 1. Health
    results.push(await testEndpoint('1. Health Check', `${targetBase}/health`, { method: 'GET' }));

    // 2. Auth Web - Login Admin
    const loginAdminRes = await testEndpoint('2. Auth Web Login (admin)', `${targetBase}/api/autenticacion/iniciar`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ usuario: 'admin', password: 'Admin123!', origen: 'web' })
    });
    results.push(loginAdminRes);

    const adminCookie = loginAdminRes.cookies ? loginAdminRes.cookies[0].split(';')[0] : '';
    const adminHeaders = adminCookie ? { 'Cookie': adminCookie } : {};

    // 3. Auth Mobile - Login Pedro
    const loginPedroRes = await testEndpoint('3. Auth Mobile Login (Pedro)', `${targetBase}/api/autenticacion/iniciar`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ usuario: 'Pedro', password: 'Pedro123!', origen: 'movil' })
    });
    results.push(loginPedroRes);

    const pedroCookie = loginPedroRes.cookies ? loginPedroRes.cookies[0].split(';')[0] : '';
    const pedroHeaders = pedroCookie ? { 'Cookie': pedroCookie } : {};

    // 4. Session Check
    results.push(await testEndpoint('4. Auth Sesion Actual (Admin)', `${targetBase}/api/autenticacion/sesion`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 5. Capas Metadatos
    results.push(await testEndpoint('5. Capas Metadatos (/api/capas)', `${targetBase}/api/capas`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 6. Capa Codigos Fijos GeoJSON
    results.push(await testEndpoint('6. Capa Codigos Fijos GeoJSON', `${targetBase}/api/capas/codigos-fijos/geojson`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 7. Capa Lotes GeoJSON
    results.push(await testEndpoint('7. Capa Lotes GeoJSON', `${targetBase}/api/capas/lotes/geojson?limit=10`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 8. Capa Manzanas GeoJSON
    results.push(await testEndpoint('8. Capa Manzanas GeoJSON', `${targetBase}/api/capas/manzanas/geojson?limit=10`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 9. Capa Vias GeoJSON
    results.push(await testEndpoint('9. Capa Vias GeoJSON', `${targetBase}/api/capas/vias/geojson?limit=10`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 10. Agua Potable Codigo Fijo 1
    results.push(await testEndpoint('10. Agua Potable Ficha CF 1', `${targetBase}/api/agua-potable/codigos/1`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 11. Agua Potable Ficha Lote 1
    results.push(await testEndpoint('11. Agua Potable Ficha Lote 1', `${targetBase}/api/agua-potable/lotes/1`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 12. Rutas de Trabajo Asignadas (Mobile Pedro)
    results.push(await testEndpoint('12. Rutas Asignadas (Pedro)', `${targetBase}/api/rutas-trabajo/asignadas`, {
        method: 'GET',
        headers: pedroHeaders
    }));

    // 13. Rutas de Trabajo Zonas
    results.push(await testEndpoint('13. Rutas Trabajo Zonas', `${targetBase}/api/rutas-trabajo/zonas`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 14. Rutas Trabajo Entidades Disponibles (Corte)
    results.push(await testEndpoint('14. Entidades Disponibles (Cortes)', `${targetBase}/api/rutas-trabajo/entidades-disponibles?tipo=corte`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 15. Tracking GPS Activos
    results.push(await testEndpoint('15. Tracking Activos (Monitoreo GPS)', `${targetBase}/api/tracking/activos`, {
        method: 'GET',
        headers: adminHeaders
    }));

    // 16. Tracking Envio Posicion (Mobile Telemetria)
    const posPayload = {
        operarioId: 'Pedro',
        nombreOperario: 'Pedro (Cortador)',
        rol: 'Cortador',
        latitud: -17.7833,
        longitud: -63.1821,
        precision: 5.0,
        velocidad: 12.5,
        bateria: 85,
        estadoRed: '4G',
        timestamp: new Date().toISOString()
    };
    results.push(await testEndpoint('16. Tracking Envio Posicion (Pedro)', `${targetBase}/api/tracking/posicion`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', ...pedroHeaders },
        body: JSON.stringify(posPayload)
    }));

    // Print summary
    console.log(String('FUNCIONALIDAD').padEnd(42) + String('STATUS').padEnd(10) + String('DURACIÓN').padEnd(12) + 'RESULTADO');
    console.log('-'.repeat(85));
    let passed = 0;
    for (const r of results) {
        const mark = r.ok ? '✓ PASS' : '✗ FAIL';
        if (r.ok) passed++;
        let detail = '';
        if (r.ok) {
            if (Array.isArray(r.data)) detail = `Array(${r.data.length} items)`;
            else if (r.data && typeof r.data === 'object') {
                if (r.data.features) detail = `FeatureCollection(${r.data.features.length} features)`;
                else if (r.data.usuario) detail = `User: ${r.data.usuario} (${r.data.rol || ''})`;
                else detail = JSON.stringify(r.data).substring(0, 40);
            } else detail = String(r.data).substring(0, 40);
        } else {
            detail = r.error || (typeof r.data === 'object' ? JSON.stringify(r.data) : r.data);
        }
        console.log(`${r.name.padEnd(42)}${String(r.status).padEnd(10)}${(r.duration + 'ms').padEnd(12)}${mark} | ${detail}`);
    }
    console.log(`\nRESUMEN: ${passed}/${results.length} PASARON (${Math.round(passed/results.length*100)}%)\n`);
    return { passed, total: results.length };
}

async function auditFrontendWeb(targetBase) {
    console.log(`\n======================================================`);
    console.log(` AUDITANDO FRONTEND WEB (BLAZOR): ${targetBase}`);
    console.log(`======================================================\n`);

    const checks = [
        { name: '1. Root Page (App Shell)', path: '/' },
        { name: '2. WebGL Engine Script', path: '/js/webglEngine.js' },
        { name: '3. Map JS Core Script', path: '/js/map.js' },
        { name: '4. Map Interop Script', path: '/js/mapInterop.js' },
        { name: '5. Realtime SignalR Script', path: '/js/realtime.js' },
        { name: '6. App Settings Config', path: '/appsettings.json' }
    ];

    const results = [];
    for (const c of checks) {
        results.push(await testEndpoint(c.name, `${targetBase}${c.path}`, { method: 'GET' }));
    }

    console.log(String('COMPONENTE WEB').padEnd(35) + String('STATUS').padEnd(10) + String('DURACIÓN').padEnd(12) + 'RESULTADO');
    console.log('-'.repeat(80));
    let passed = 0;
    for (const r of results) {
        const mark = r.ok ? '✓ PASS' : '✗ FAIL';
        if (r.ok) passed++;
        console.log(`${r.name.padEnd(35)}${String(r.status).padEnd(10)}${(r.duration + 'ms').padEnd(12)}${mark}`);
    }
    console.log(`\nRESUMEN WEB: ${passed}/${results.length} PASARON (${Math.round(passed/results.length*100)}%)\n`);
}

async function main() {
    console.log("INICIANDO AUDITORÍA COMPLETA DEL SISTEMA ARQUIS SIG\n");
    await runAudit('http://127.0.0.1:5080');
    await runAudit('https://apiarquis.gerlextech.com');
    await auditFrontendWeb('http://127.0.0.1:5180');
}

main().catch(console.error);
