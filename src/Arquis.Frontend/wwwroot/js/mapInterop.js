// ── Motor de mapa Arquis ─────────────────────────────────────────────────────
// Inicializado desde Blazor: JS.InvokeVoidAsync("arquis.init", dotNetRef)
// ────────────────────────────────────────────────────────────────────────────
window.arquis = (() => {
    let map, api, dotNetRef = null;
    const layerState = new Map();
    let selectedLayer = null, selectedId = null, selectedFeature = null;
    let selectedGraphic = null, selectedHaloGraphic = null, selectionLabel = null;
    let refreshTimer = null, detailVersion = 0, refreshVersion = 0;
    let resizeObserver = null, windowResizeHandler = null;
    let currentWaterFilter = 'all'; // 'all', 'with', 'without'

    // RF-WEB-03: Mapas Base (OSM, Google Satélite/Híbrido, Esri World Imagery y CartoDB Dark)
    let currentBasemap = 'osm';
    let osmTileLayer = null;
    let googleHybridLayer = null;
    let esriSatLayer = null;
    let cartoDarkLayer = null;

    // RF-WEB-04 & RF-WEB-05: Punto de Partida y Ruteo Dijkstra
    let isSelectingDeparturePoint = false;
    let departureMarker = null;
    let departureDotNetCallback = null;
    let currentDijkstraLayer = null;
    let routeStopMarkers = [];
    let is3DTiltActive = false;

    // ── SIG VECTOR STUDIO WEB: Estado de Dibujo y Edición Vectorial ────────────
    let editorMode = 'navigate'; // 'navigate','draw_manzana','draw_lote','draw_point','draw_via','edit_vertices','delete_box','pick_coords'
    let editorCallbackRef = null;
    let pickCallbackRef = null;
    let editorOverlayGroup = null;
    let drawPoints = [];
    let drawPreviewShape = null;
    let drawVertexMarkers = [];
    let drawGuideLine = null;
    let boxStartLatLng = null;
    let boxSelectionRect = null;
    let editHandles = [];
    let editPreviewLayer = null;
    let pickedPinMarker = null;
    let editorKeyHandler = null;

    // RF-WEB-01: Temporizador de Inactividad de 15 Minutos
    let inactivityTimer = null;
    const INACTIVITY_LIMIT_MS = 15 * 60 * 1000;

    function resetInactivityTimer() {
        clearTimeout(inactivityTimer);
        inactivityTimer = setTimeout(() => {
            alert('Aviso de Seguridad (RF-WEB-01): Su sesión se cerró automáticamente tras 15 minutos de inactividad.');
            fetch(`${api}/api/autenticacion/cerrar`, { method: 'POST', credentials: 'include' })
                .finally(() => { window.location.href = '/'; });
        }, INACTIVITY_LIMIT_MS);
    }
    ['mousedown', 'mousemove', 'keydown', 'scroll', 'touchstart'].forEach(evt => {
        window.addEventListener(evt, resetInactivityTimer, { passive: true });
    });

    /* helpers */
    const esc = v => String(v ?? '').replace(/[&<>'"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', "'": '&#39;', '"': '&quot;' }[c]));
    const titleOf = k => ({ manzanas: 'Manzanas', lotes: 'Lotes', codigosfijos: 'Códigos fijos', vias: 'Vías' }[k] || k);
    const waterSymbol = has => `<svg viewBox="0 0 32 32" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M4 15h6v-4h11v4h5v6h-6v-2H10v2H4zM15 11V6M10 6h10"/><path d="M23 24s-3 3-3 4a3 3 0 0 0 6 0c0-1-3-4-3-4z"/>${has ? '' : '<path d="M4 4l24 24" stroke-width="3"/>'}</svg>`;
    const $ = id => document.getElementById(id);
    const ww = () => $('showWithWater');
    const wo = () => $('showWithoutWater');

    /* filtros agua */
    function waterVisible(key, feature) {
        if (currentWaterFilter === 'with') {
            if (key === 'codigosfijos') return true;
            if (key === 'lotes') return feature.properties?.TieneAgua === true;
            return true;
        }
        if (currentWaterFilter === 'without') {
            if (key === 'codigosfijos') return false;
            if (key === 'lotes') return feature.properties?.TieneAgua !== true;
            return true;
        }

        // Si no se usa filtro global, usar checkboxes tradicionales del sidebar si existen
        if (key === 'codigosfijos') return ww()?.checked ?? true;
        if (key === 'lotes') return (feature.properties?.TieneAgua ? ww() : wo())?.checked ?? true;
        return true;
    }

    /* capas */
    function syncSymbols(st) {
        if (st.visible && map && map.getZoom() >= 17) st.symbols.addTo(map);
        else if (map) map.removeLayer(st.symbols);
    }
    function renderLayer(st) {
        if (!st) return;
        st.group.clearLayers(); st.symbols.clearLayers();
        if (st.data) st.group.addData(st.data);
        syncSymbols(st);
    }
    function applyWaterFilters() {
        for (const [key, st] of layerState) {
            if (key === 'lotes' || key === 'codigosfijos') renderLayer(st);
        }
        if (selectedFeature && !waterVisible(selectedLayer, selectedFeature)) {
            clearSelectionGraphics();
            selectedFeature = selectedLayer = selectedId = null;
            ++detailVersion;
            $('detailPanel')?.classList.add('d-none');
        }
        renderLegend();
    }

    /* estilos */
    function styleFor(key, meta) {
        return _f => {
            if (key === 'codigosfijos') return meta.style || {};
            if (key === 'lotes') return { color: meta.style?.color || '#38bdf8', weight: 1.5, fillOpacity: .14 };
            return { color: meta.style?.color || '#333', weight: meta.style?.weight || 2, fillOpacity: meta.style?.fillOpacity ?? 0.08 };
        };
    }
    function waterMarker(latlng, has, label) {
        const icon = L.divIcon({ className: `water-marker ${has ? 'water-yes' : 'water-no'}`, html: `<span>${waterSymbol(has)}</span>`, iconSize: [22, 22], iconAnchor: [11, 11] });
        return L.marker(latlng, { icon, title: label }).bindTooltip(esc(label));
    }
    function pointFor(meta, feature, latlng) {
        return L.circleMarker(latlng, { radius: 3, color: meta.style?.color || '#f59e0b', weight: 1, fillOpacity: .8 })
            .bindTooltip(esc(`Código fijo ${feature.properties?.CodFijo ?? feature.id}`));
    }

    /* leyenda */
    function renderLegend() {
        const legend = $('legend'); if (!legend) return;
        const has = currentWaterFilter !== 'without' && (ww()?.checked ?? true);
        const sin = currentWaterFilter !== 'with' && (wo()?.checked ?? true);
        legend.innerHTML = '';
        for (const [key, st] of layerState) {
            if (!st.visible) continue;
            if (key === 'codigosfijos') {
                if (has) legend.insertAdjacentHTML('beforeend', `<div class="small mb-2"><span class="legend-dot" style="background:#f59e0b"></span>Códigos fijos</div>`);
            } else if (key === 'lotes') {
                if (has || sin) legend.insertAdjacentHTML('beforeend', `<div class="small mb-2"><span class="legend-swatch" style="background:${st.meta.style?.color || '#38bdf8'}"></span>Lotes</div>`);
                if (has) legend.insertAdjacentHTML('beforeend', `<div class="small mb-2 water-legend"><span class="water-yes">${waterSymbol(true)}</span>Con agua</div>`);
                if (sin) legend.insertAdjacentHTML('beforeend', `<div class="small mb-2 water-legend"><span class="water-no">${waterSymbol(false)}</span>Sin agua</div>`);
            } else {
                legend.insertAdjacentHTML('beforeend', `<div class="small mb-2"><span class="legend-swatch" style="background:${st.meta.style?.color || '#333'}"></span>${esc(st.meta.title)}</div>`);
            }
        }
        if (!legend.children.length) legend.innerHTML = '<span class="small text-secondary">Sin capas visibles.</span>';
    }

    /* refresh */
    function currentBbox() { if (!map) return ''; const b = map.getBounds(); return [b.getWest(), b.getSouth(), b.getEast(), b.getNorth()].join(','); }
    async function refreshVisibleLayers() {
        if (!map) return;
        const version = ++refreshVersion;
        $('loading')?.classList.remove('d-none');
        try {
            const jobs = [];
            for (const [key, st] of layerState) {
                if (!st.visible) continue;
                const limit = key === 'lotes' ? 1200 : key === 'codigosfijos' ? 1200 : 1200;
                jobs.push((async () => {
                    const r = await fetch(`${api}/api/capas/${key}/geojson?bbox=${encodeURIComponent(currentBbox())}&limit=${limit}`, { credentials: 'include' });
                    if (!r.ok) return;
                    const gj = await r.json();
                    if (version !== refreshVersion) return;
                    st.data = gj; renderLayer(st);
                })());
            }
            await Promise.all(jobs);
        } finally { if (version === refreshVersion) $('loading')?.classList.add('d-none'); }
    }
    function scheduleRefresh() { clearTimeout(refreshTimer); refreshTimer = setTimeout(refreshVisibleLayers, 250); }

    /* metadatos */
    async function loadMetadata() {
        const r = await fetch(`${api}/api/capas`, { credentials: 'include' });
        if (r.status === 401) { location.href = '/'; return; }
        if (!r.ok) throw new Error('No se pudo cargar el catálogo de capas.');
        const metas = await r.json();
        const ctl = $('layerControl'); if (ctl) ctl.innerHTML = '';

        metas.forEach(meta => {
            const key = meta.key, symbols = L.layerGroup();
            const g = L.geoJSON(null, {
                filter: f => waterVisible(key, f),
                style: styleFor(key, meta),
                pointToLayer: (f, ll) => pointFor(meta, f, ll),
                onEachFeature: (feature, layer) => {
                    layer.on('click', (e) => {
                        if (isSelectingDeparturePoint || (editorMode && editorMode !== 'navigate' && editorMode !== 'edit_vertices')) {
                            return;
                        }
                        L.DomEvent.stopPropagation(e);
                        selectFeature(key, feature, layer);
                    });
                    if (key === 'lotes') {
                        const p = feature.properties;
                        if (p && p.AguaLatitud && p.AguaLongitud) {
                            waterMarker([p.AguaLatitud, p.AguaLongitud], p.TieneAgua, `${p.TieneAgua ? 'Con agua' : 'Sin agua'} · Lote ${p.NroLote ?? feature.id}`)
                                .on('click', (e) => {
                                    if (isSelectingDeparturePoint || (editorMode && editorMode !== 'navigate' && editorMode !== 'edit_vertices')) {
                                        return;
                                    }
                                    L.DomEvent.stopPropagation(e);
                                    selectFeature(key, feature, layer);
                                }).addTo(symbols);
                        }
                    }
                }
            });
            const state = { meta, group: g, symbols, visible: true };
            layerState.set(key, state); g.addTo(map); syncSymbols(state);

            if (ctl) {
                const id = `layer-${key}`;
                ctl.insertAdjacentHTML('beforeend', `<div class="form-check"><input class="form-check-input" type="checkbox" id="${id}" checked><label class="form-check-label" for="${id}">${esc(meta.title)}</label></div>`);
                $(id).addEventListener('change', e => {
                    const st = layerState.get(key); if (!st) return;
                    st.visible = e.target.checked;
                    if (st.visible) st.group.addTo(map); else map.removeLayer(st.group);
                    syncSymbols(st); renderLegend(); scheduleRefresh();
                });
            }
        });

        renderLegend();
        const extents = metas.map(x => x.extent).filter(x => Array.isArray(x) && x.length === 4);
        if (extents.length) {
            const minX = Math.min(...extents.map(x => Number(x[0])));
            const minY = Math.min(...extents.map(x => Number(x[1])));
            const maxX = Math.max(...extents.map(x => Number(x[2])));
            const maxY = Math.max(...extents.map(x => Number(x[3])));
            if ([minX, minY, maxX, maxY].every(Number.isFinite) && Math.abs(minY) <= 90 && Math.abs(maxY) <= 90) {
                map.fitBounds([[minY, minX], [maxY, maxX]], { padding: [20, 20] });
            }
        }
        await refreshVisibleLayers();
    }

    /* selección y alumbrado */
    function clearSelectionGraphics() {
        if (selectedGraphic && map) map.removeLayer(selectedGraphic);
        if (selectedHaloGraphic && map) map.removeLayer(selectedHaloGraphic);
        if (selectionLabel && map) map.removeLayer(selectionLabel);
        selectedGraphic = selectedHaloGraphic = selectionLabel = null;
    }

    function selectionName(key, feature) {
        const p = feature.properties || {};
        if (key === 'vias') return p.Nombre || 'Vía seleccionada';
        if (key === 'lotes') return `Lote ${p.NroLote ?? feature.id}`;
        if (key === 'manzanas') return `UV ${p.UV ?? '-'} · MZA ${p.MZA ?? feature.id}`;
        return `Código ${p.CodFijo ?? feature.id}`;
    }

    function selectFeature(key, feature, layer, flyTo = false) {
        if (!waterVisible(key, feature)) {
            const rs = $('resultStatus'); if (rs) rs.textContent = 'La entidad está oculta por el filtro de agua.';
            return;
        }
        selectedFeature = feature; selectedLayer = key; selectedId = feature.id;
        clearSelectionGraphics();

        try {
            selectedGraphic = L.geoJSON(feature, {
                pane: 'selectionPane', interactive: false,
                style: {
                    color: '#1a73e8',
                    weight: 3.5,
                    opacity: 0.95,
                    fillColor: '#1a73e8',
                    fillOpacity: 0.18,
                    lineCap: 'round',
                    lineJoin: 'round'
                },
                pointToLayer: (_, ll) => L.circleMarker(ll, {
                    pane: 'selectionPane',
                    radius: 9,
                    color: '#ffffff',
                    weight: 3,
                    fillColor: '#1a73e8',
                    fillOpacity: 1
                })
            }).addTo(map);

            selectedGraphic.eachLayer(i => i.bringToFront?.());

            // Cálculo seguro de coordenadas centrales para evitar NaN
            let centerLatLng = null;
            if (feature.geometry && feature.geometry.type === 'Point' && Array.isArray(feature.geometry.coordinates)) {
                const lng = Number(feature.geometry.coordinates[0]);
                const lat = Number(feature.geometry.coordinates[1]);
                if (Number.isFinite(lat) && Number.isFinite(lng) && Math.abs(lat) <= 90) {
                    centerLatLng = L.latLng(lat, lng);
                }
            } else if (selectedGraphic && typeof selectedGraphic.getBounds === 'function') {
                try {
                    const bounds = selectedGraphic.getBounds();
                    if (bounds && typeof bounds.isValid === 'function' && bounds.isValid()) {
                        const c = bounds.getCenter();
                        if (c && Number.isFinite(c.lat) && Number.isFinite(c.lng) && Math.abs(c.lat) <= 90) {
                            centerLatLng = c;
                        }
                    }
                } catch (_) {}
            }

            if (centerLatLng) {
                selectionLabel = L.marker(centerLatLng, {
                    interactive: false,
                    icon: L.divIcon({
                        className: 'selection-label-clean',
                        html: `<span class="google-pin-label">${esc(selectionName(key, feature))}</span>`,
                        iconAnchor: [0, 32]
                    })
                }).addTo(map);
            }

            if (flyTo) {
                if (Array.isArray(feature.bbox) && feature.bbox.length >= 4) {
                    flyToBbox(feature.bbox);
                } else if (centerLatLng) {
                    safeFlyTo(centerLatLng, Math.max(map.getZoom(), 18), { animate: true, duration: 1.0 });
                }
            }
        } catch (e) {
            console.warn('Error dibujando selección gráfica:', e);
        }

        // Notificar a Blazor reactivamente
        if (dotNetRef) {
            try {
                dotNetRef.invokeMethodAsync(
                    'OnFeatureSelectedFromMap',
                    key,
                    Number(feature.id),
                    JSON.stringify(feature.properties || {}),
                    feature.bbox || null
                );
            } catch (err) {
                console.warn('Error notificando a Blazor:', err);
            }
        }

        showDetail(key, feature);
        document.querySelectorAll('.result-item').forEach(x => x.classList.toggle('active', x.dataset.layer === key && String(x.dataset.id) === String(feature.id)));

        if (editorMode === 'edit_vertices') {
            startVertexEditingSelected();
        }
    }

    // Leaflet 1.9: flyTo hacia el mismo centro en que ya esta el mapa (p. ej. "Centrar" dos veces)
    // divide por cero y lanza "Invalid LatLng (NaN, NaN)" en cada cuadro de la animacion.
    // Tambien falla si el contenedor mide 0 px. Estas funciones lo evitan.
    function mapaListo() {
        if (!map) return false;
        try { map.invalidateSize(false); } catch (_) {}
        const size = map.getSize();
        return size.x > 0 && size.y > 0;
    }

    function safeFlyTo(latlng, zoom, opts) {
        if (!map) return;
        let destino;
        try { destino = L.latLng(latlng); } catch (_) { return; }
        if (!destino || !Number.isFinite(destino.lat) || !Number.isFinite(destino.lng) || Math.abs(destino.lat) > 90) return;
        const z = Number.isFinite(zoom) ? Math.min(zoom, map.getMaxZoom() || 22) : map.getZoom();
        try {
            if (!mapaListo()) { map.setView(destino, z, { animate: false }); return; }
            const pxActual = map.project(map.getCenter(), map.getZoom());
            const pxDestino = map.project(destino, map.getZoom());
            if (pxActual.distanceTo(pxDestino) < 2) {
                if (z !== map.getZoom()) map.setView(destino, z, { animate: true });
                return;
            }
            map.flyTo(destino, z, opts || { animate: true, duration: 1.0 });
        } catch (e) {
            console.warn('flyTo fallo, se usa setView:', e);
            try { map.setView(destino, z, { animate: false }); } catch (_) {}
        }
    }

    function safeFlyToBounds(bounds, opts) {
        if (!map) return;
        let b;
        try { b = L.latLngBounds(bounds); } catch (_) { return; }
        if (!b || !b.isValid()) return;
        const o = opts || {};
        const pad = Array.isArray(o.padding) ? o.padding : [0, 0];
        try {
            if (!mapaListo()) { map.fitBounds(b, { padding: pad, maxZoom: o.maxZoom, animate: false }); return; }
            let zoom = map.getBoundsZoom(b, false, L.point(pad[0] * 2, pad[1] * 2));
            if (Number.isFinite(o.maxZoom)) zoom = Math.min(zoom, o.maxZoom);
            safeFlyTo(b.getCenter(), zoom, { animate: true, duration: o.duration || 1.0 });
        } catch (e) {
            console.warn('flyToBounds fallo, se usa fitBounds:', e);
            try { map.fitBounds(b, { padding: pad, maxZoom: o.maxZoom, animate: false }); } catch (_) {}
        }
    }

    function flyToBbox(bbox) {
        if (!map || !Array.isArray(bbox) || bbox.length < 4) return;
        const minX = Number(bbox[0]);
        const minY = Number(bbox[1]);
        const maxX = Number(bbox[2]);
        const maxY = Number(bbox[3]);

        if (![minX, minY, maxX, maxY].every(Number.isFinite)) return;
        if (Math.abs(minY) > 90 || Math.abs(maxY) > 90) return;

        // Si es un punto o bbox plano (minX == maxX)
        const isPoint = Math.abs(minX - maxX) < 0.0000001 && Math.abs(minY - maxY) < 0.0000001;
        if (isPoint) {
            safeFlyTo([minY, minX], Math.max(map.getZoom(), 18), { animate: true, duration: 1.0 });
        } else {
            const south = Math.min(minY, maxY);
            const north = Math.max(minY, maxY);
            const west = Math.min(minX, maxX);
            const east = Math.max(minX, maxX);
            safeFlyToBounds([[south, west], [north, east]], { padding: [50, 50], maxZoom: 19, duration: 1.0 });
        }
    }

    /* detalle en DOM legacy (compatibilidad) */
    function showDetail(key, feature) {
        const panel = $('detailPanel'), content = $('detailContent');
        if (!panel || !content) return;
        const version = ++detailVersion, water = key === 'codigosfijos' || key === 'lotes';
        let html = `<div class="small text-secondary mb-2">${titleOf(key)} · ID ${esc(feature.id ?? '')}</div>`;
        if (water) html += '<section id="waterDetail"><h3 class="h6">Agua potable</h3><p class="small anim-pulse">Consultando datos…</p></section>';
        content.innerHTML = html;
        if (water) loadWaterDetail(key, feature.id, version);
    }

    async function loadWaterDetail(key, id, version) {
        const alive = () => version === detailVersion && !$('detailPanel')?.classList.contains('d-none');
        try {
            const r = await fetch(`${api}/api/agua-potable/${key === 'lotes' ? 'lotes' : 'codigos'}/${id}`, { credentials: 'include' });
            if (!r.ok || !alive()) return;
            const ficha = await r.json();
            const section = $('waterDetail'); if (!section) return;
            let html = `<h3 class="h6">Agua potable</h3><p class="fw-semibold ${ficha.tieneAgua ? 'text-primary' : 'text-danger'}">${ficha.tieneAgua ? 'Con código fijo' : 'Sin código fijo'}</p>`;
            section.innerHTML = html;
        } catch (_) {}
    }

    /* búsqueda legacy del sidebar */
    async function doSearch() {
        const text = $('searchText')?.value.trim();
        const rs = $('resultStatus'), res = $('results'), rc = $('resultCount');
        if (!text) { if (rs) rs.textContent = 'Escriba un criterio de búsqueda.'; return; }
        if (rs) rs.textContent = 'Buscando…'; if (res) res.innerHTML = '';
        const r = await fetch(`${api}/api/busqueda?texto=${encodeURIComponent(text)}&tamano=100`, { credentials: 'include' });
        if (!r.ok) { if (rs) rs.textContent = 'No se pudo ejecutar la búsqueda.'; return; }
        const rows = await r.json();
        if (rc) rc.textContent = rows.length;
        if (!rows.length) { if (rs) rs.textContent = 'Sin resultados.'; return; }
        if (rs) rs.textContent = `${rows.length} resultado(s). Seleccione uno para acercar.`;
        rows.forEach(row => {
            const btn = document.createElement('button');
            btn.type = 'button';
            btn.className = 'list-group-item list-group-item-action result-item';
            btn.dataset.layer = row.layer; btn.dataset.id = row.id;
            btn.innerHTML = `<div class="fw-semibold">${esc(row.label)}</div><small class="text-secondary">${titleOf(row.layer)} · ID ${row.id}</small>`;
            btn.addEventListener('click', () => highlightFeature(row.layer, row.id, true));
            res?.appendChild(btn);
        });
    }

    async function highlightFeature(layer, id, flyTo = true) {
        try {
            const r = await fetch(`${api}/api/capas/${layer}/${id}`, { credentials: 'include' });
            if (!r.ok) return;
            const feature = await r.json();
            selectFeature(layer, feature, null, flyTo);
        } catch (e) {
            console.error('Error resaltando entidad:', e);
        }
    }

    function clearResults() {
        if ($('results')) $('results').innerHTML = '';
        if ($('resultCount')) $('resultCount').textContent = '0';
        if ($('resultStatus')) $('resultStatus').textContent = 'Sin consulta activa.';
        if ($('searchText')) $('searchText').value = '';
        clearSelectionGraphics();
        $('detailPanel')?.classList.add('d-none');
    }

    /* control de filtros desde Blazor */
    function setWaterFilter(mode) {
        // mode: 'all' (0), 'with' (1), 'without' (2)
        if (mode === 0 || mode === '0' || mode === 'Todos' || mode === 'all') currentWaterFilter = 'all';
        else if (mode === 1 || mode === '1' || mode === 'SoloConAgua' || mode === 'with') currentWaterFilter = 'with';
        else if (mode === 2 || mode === '2' || mode === 'SoloSinAgua' || mode === 'without') currentWaterFilter = 'without';
        else currentWaterFilter = 'all';

        applyWaterFilters();
    }

    function setLayerVisibility(key, visible) {
        const st = layerState.get(key);
        if (!st || !map) return;
        st.visible = !!visible;
        if (st.visible) st.group.addTo(map); else map.removeLayer(st.group);
        syncSymbols(st); renderLegend(); scheduleRefresh();
    }

    function centerOnCoords(lat, lon, zoom = 18) {
        const latN = Number(lat);
        const lonN = Number(lon);
        if (map && Number.isFinite(latN) && Number.isFinite(lonN) && Math.abs(latN) <= 90) {
            safeFlyTo([latN, lonN], zoom, { animate: true, duration: 1.0 });
        }
    }

    /* init */
    async function init(dotNet) {
        if (dotNet) dotNetRef = dotNet;
        const appEl = $('app');
        const mapEl = $('map');
        if (!mapEl) return;
        api = (appEl?.dataset?.api || '').replace(/\/$/, '');

        const mapContainer = $('map');
        if (!mapContainer) return;

        // Si ya existía un mapa previo en memoria, verificar si su contenedor fue desprendido del DOM
        if (map) {
            try {
                const prevContainer = map.getContainer ? map.getContainer() : null;
                if (!prevContainer || prevContainer !== mapContainer || !document.body.contains(prevContainer)) {
                    map.remove();
                    map = null;
                    layerState.clear();
                    operariosLayer = null;
                    routeHistoryLayer = null;
                    rutasTrabajoLayer = null;
                    operarioMarkers.clear();
                    selectedGraphic = selectedHaloGraphic = selectionLabel = null;
                    currentDijkstraLayer = null;
                    departureMarker = null;
                    routeStopMarkers = [];
                }
            } catch (err) {
                console.warn('Limpiando mapa huérfano:', err);
                map = null;
            }
        }

        // Si el elemento en el DOM tiene _leaflet_id previo (quedó de un render anterior)
        if (mapContainer._leaflet_id && !map) {
            try { delete mapContainer._leaflet_id; } catch (_) { mapContainer._leaflet_id = undefined; }
        }

        if (!map) {
            layerState.clear();
            operariosLayer = null;
            routeHistoryLayer = null;
            rutasTrabajoLayer = null;
            operarioMarkers.clear();
            departureMarker = null;
            currentDijkstraLayer = null;
            routeStopMarkers = [];

            map = L.map(mapContainer, { zoomControl: false, preferCanvas: true }).setView([-16.400, -60.960], 15);
            L.control.zoom({ position: 'bottomright' }).addTo(map);
            map.createPane('selectionPane').style.zIndex = 650;
            map.createPane('editorPane').style.zIndex = 680;
            
            osmTileLayer = L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', { 
                maxZoom: 22, 
                maxNativeZoom: 19, 
                attribution: '&copy; OpenStreetMap contributors' 
            });
            googleHybridLayer = L.tileLayer('https://mt1.google.com/vt/lyrs=y&x={x}&y={y}&z={z}', {
                maxZoom: 22,
                maxNativeZoom: 20,
                attribution: '&copy; Google Maps Satélite/Híbrido'
            });
            esriSatLayer = L.tileLayer('https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}', {
                maxZoom: 22,
                maxNativeZoom: 19,
                attribution: '&copy; Esri World Imagery'
            });
            cartoDarkLayer = L.tileLayer('https://a.basemaps.cartocdn.com/dark_all/{z}/{x}/{y}.png', {
                maxZoom: 22,
                maxNativeZoom: 19,
                attribution: '&copy; CartoDB Dark Matter'
            });
            osmTileLayer.addTo(map);
            editorOverlayGroup = L.layerGroup().addTo(map);

            L.control.scale({ imperial: false, position: 'bottomright' }).addTo(map);

            map.on('mousemove', e => {
                const el = $('coords');
                if (el) el.textContent = `Lon: ${e.latlng.lng.toFixed(6)} · Lat: ${e.latlng.lat.toFixed(6)}`;
                handleEditorMouseMove(e);
            });
            map.on('mousedown', handleEditorMouseDown);
            map.on('mouseup', handleEditorMouseUp);
            map.on('dblclick', handleEditorDblClick);
            map.on('moveend', scheduleRefresh);
            map.on('zoomend', () => { for (const st of layerState.values()) syncSymbols(st); });

            // Click en mapa: selección, punto de partida o herramientas de Vector Studio
            map.on('click', (e) => {
                if (isSelectingDeparturePoint) {
                    isSelectingDeparturePoint = false;
                    const mapEl = $('map');
                    if (mapEl) mapEl.style.cursor = '';
                    setDeparturePoint(e.latlng.lat, e.latlng.lng, 'Punto de Partida Fijado');
                    if (departureDotNetCallback) {
                        try {
                            departureDotNetCallback.invokeMethodAsync('OnDeparturePointPicked', e.latlng.lat, e.latlng.lng);
                        } catch (_) {}
                    }
                    return;
                }
                if (editorMode && editorMode !== 'navigate' && editorMode !== 'edit_vertices') {
                    handleEditorClick(e);
                    return;
                }
                stopVertexEditing();
                clearSelectionGraphics();
                if (dotNetRef) {
                    try { dotNetRef.invokeMethodAsync('OnClearSelectionFromMap'); } catch (_) {}
                }
            });

            if (editorKeyHandler) window.removeEventListener('keydown', editorKeyHandler);
            editorKeyHandler = handleEditorKeyDown;
            window.addEventListener('keydown', editorKeyHandler);

            windowResizeHandler = () => {
                if (map) map.invalidateSize();
            };
            window.addEventListener('resize', windowResizeHandler);

            // Paneles y modales cambian el tamano del contenedor sin redimensionar la ventana:
            // sin esto Leaflet sigue con el tamano viejo y el mapa queda en blanco o cortado.
            if (typeof ResizeObserver === 'function') {
                let pendiente = null;
                resizeObserver = new ResizeObserver(() => {
                    if (pendiente) cancelAnimationFrame(pendiente);
                    pendiente = requestAnimationFrame(() => { if (map) map.invalidateSize(false); });
                });
                resizeObserver.observe(mapContainer);
            }
        }

        // Forzar cálculo de dimensiones de Leaflet para prevenir mapa en blanco
        setTimeout(() => { if (map) map.invalidateSize(); }, 60);
        setTimeout(() => { if (map) map.invalidateSize(); }, 250);
        setTimeout(() => { if (map) map.invalidateSize(); }, 700);

        $('showWithWater')?.addEventListener('change', applyWaterFilters);
        $('showWithoutWater')?.addEventListener('change', applyWaterFilters);
        $('searchBtn')?.addEventListener('click', doSearch);
        $('searchText')?.addEventListener('keydown', e => { if (e.key === 'Enter') doSearch(); });
        $('clearBtn')?.addEventListener('click', clearResults);
        $('detailClose')?.addEventListener('click', () => $('detailPanel')?.classList.add('d-none'));
        $('toggleSidebar')?.addEventListener('click', () => $('sidebar')?.classList.toggle('open'));

        try { await loadMetadata(); }
        catch (e) {
            const rs = $('resultStatus');
            if (rs) rs.textContent = 'No se pudo conectar con el catálogo cartográfico. Por favor verifica que el servidor esté en funcionamiento.';
            if (dotNetRef) {
                try {
                    dotNetRef.invokeMethodAsync('OnMapError', 'Servidor de Mapas No Disponible', 'No fue posible cargar las capas territoriales. Verifica que el backend esté activo.');
                } catch (_) {}
            }
        }
    }

    // ── GESTIÓN DE OPERARIOS EN VIVO Y RUTAS ─────────────────────────────────
    let operariosLayer = null;
    let routeHistoryLayer = null;
    let rutasTrabajoLayer = null;
    const operarioMarkers = new Map();
    let historyPlaybackTimer = null;

    function ensureLayers() {
        if (!map) return;
        if (!operariosLayer) { operariosLayer = L.layerGroup().addTo(map); }
        if (!routeHistoryLayer) { routeHistoryLayer = L.layerGroup().addTo(map); }
        if (!rutasTrabajoLayer) { rutasTrabajoLayer = L.layerGroup().addTo(map); }
    }

    function updateOperarioMarker(op) {
        if (!map) return;
        ensureLayers();

        const id = op.operarioId || op.id;
        const lat = op.latitud;
        const lng = op.longitud;
        const nombre = op.nombreOperario || 'Operario';
        const rol = (op.rol || 'cortador').toLowerCase();
        const rumbo = op.rumbo || 0;
        const vel = op.velocidad != null ? Number(op.velocidad).toFixed(0) : 0;
        const bat = op.bateria != null ? op.bateria : 100;

        const isReconector = rol.includes('recon') || rol.includes('agua') || rol.includes('restitu');
        const rolClass = isReconector ? 'reconector' : 'cortador';
        const iconSymbol = isReconector ? 'bi-droplet-fill' : 'bi-slash-circle';

        const html = `
            <div class="operario-live-marker">
                <div class="radar-ping"></div>
                <div class="operario-core-icon ${rolClass}" style="transform: rotate(${rumbo}deg);">
                    <i class="bi ${iconSymbol}"></i>
                </div>
                <div class="operario-label-tag">
                    ${esc(nombre)} · ${vel} km/h · Bat: ${bat}%
                </div>
            </div>
        `;

        const icon = L.divIcon({
            className: 'operario-div-icon',
            html: html,
            iconSize: [44, 44],
            iconAnchor: [22, 22]
        });

        if (operarioMarkers.has(id)) {
            const marker = operarioMarkers.get(id);
            marker.setLatLng([lat, lng]);
            marker.setIcon(icon);
        } else {
            const marker = L.marker([lat, lng], { icon }).addTo(operariosLayer);
            marker.bindPopup(`
                <div style="font-family:sans-serif; min-width:180px;">
                    <div style="font-weight:700; color:#202124; font-size:0.95rem; margin-bottom:4px;">${esc(nombre)}</div>
                    <div style="color:#5f6368; font-size:0.8rem; margin-bottom:6px;">Rol: <strong>${esc(op.rol || 'Técnico')}</strong></div>
                    <div style="font-size:0.8rem; display:grid; gap:3px;">
                        <div><svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="#1a73e8" stroke-width="2" style="vertical-align:middle; margin-right:4px;"><path d="M21 10c0 7-9 13-9 13s-9-6-9-13a9 9 0 0 1 18 0z"></path><circle cx="12" cy="10" r="3"></circle></svg> Coords: ${lat.toFixed(5)}, ${lng.toFixed(5)}</div>
                        <div><svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="#5f6368" stroke-width="2" style="vertical-align:middle; margin-right:4px;"><polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"></polygon></svg> Velocidad: ${vel} km/h</div>
                        <div><svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="#5f6368" stroke-width="2" style="vertical-align:middle; margin-right:4px;"><circle cx="12" cy="12" r="10"></circle><polygon points="16.24 7.76 14.12 14.12 7.76 16.24 9.88 9.88 16.24 7.76"></polygon></svg> Rumbo: ${rumbo}°</div>
                        <div><svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="#188038" stroke-width="2" style="vertical-align:middle; margin-right:4px;"><rect x="1" y="6" width="18" height="12" rx="2"></rect><line x1="23" y1="11" x2="23" y2="13"></line></svg> Batería: ${bat}%</div>
                    </div>
                </div>
            `);
            operarioMarkers.set(id, marker);
        }
    }

    function removeOperarioMarker(id) {
        if (operarioMarkers.has(id)) {
            const m = operarioMarkers.get(id);
            if (operariosLayer) operariosLayer.removeLayer(m);
            operarioMarkers.delete(id);
        }
    }

    function clearOperarioMarkers() {
        if (operariosLayer) operariosLayer.clearLayers();
        operarioMarkers.clear();
    }

    // Historial con Animación tipo Google Timeline
    function showRouteHistory(puntos, animate = true) {
        if (!map || !puntos || puntos.length === 0) return;
        ensureLayers();
        clearRouteHistory();

        const validPuntos = puntos.filter(p => Number.isFinite(Number(p.latitud)) && Number.isFinite(Number(p.longitud)));
        if (validPuntos.length === 0) return;
        const latlngs = validPuntos.map(p => [Number(p.latitud), Number(p.longitud)]);

        // Polilínea de fondo brillante y línea principal
        const polylineGlow = L.polyline(latlngs, {
            color: '#8ab4f8',
            weight: 8,
            opacity: 0.5,
            lineCap: 'round',
            lineJoin: 'round'
        }).addTo(routeHistoryLayer);

        const polyline = L.polyline(latlngs, {
            color: '#1a73e8',
            weight: 4,
            opacity: 0.9,
            lineCap: 'round',
            lineJoin: 'round'
        }).addTo(routeHistoryLayer);

        // Marcador Inicio
        const pInicio = validPuntos[0];
        const horaInicio = pInicio.timestamp ? new Date(pInicio.timestamp).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) : 'Inicio';
        const startIcon = L.divIcon({
            className: 'history-flag-icon',
            html: `<div class="history-point-flag"><i class="bi bi-geo-alt-fill"></i> ${horaInicio}</div>`,
            iconSize: [60, 24],
            iconAnchor: [30, 24]
        });
        L.marker([Number(pInicio.latitud), Number(pInicio.longitud)], { icon: startIcon }).addTo(routeHistoryLayer);

        // Marcador Fin
        const pFin = validPuntos[validPuntos.length - 1];
        const horaFin = pFin.timestamp ? new Date(pFin.timestamp).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) : 'Fin';
        const endIcon = L.divIcon({
            className: 'history-flag-icon',
            html: `<div class="history-point-flag end"><i class="bi bi-flag-fill"></i> ${horaFin}</div>`,
            iconSize: [60, 24],
            iconAnchor: [30, 24]
        });
        L.marker([Number(pFin.latitud), Number(pFin.longitud)], { icon: endIcon }).addTo(routeHistoryLayer);

        // Ajustar vista a toda la ruta
        const bounds = polyline.getBounds();
        if (bounds && bounds.isValid()) {
            map.fitBounds(bounds, { padding: [50, 50], maxZoom: 18 });
        }

        // Animación de recorrido en el tiempo
        if (animate && validPuntos.length > 1) {
            const travelerIcon = L.divIcon({
                className: 'traveler-icon',
                html: '<div class="history-traveler-marker"><i class="bi bi-truck"></i></div>',
                iconSize: [34, 34],
                iconAnchor: [17, 17]
            });

            const travelerMarker = L.marker([Number(pInicio.latitud), Number(pInicio.longitud)], { icon: travelerIcon }).addTo(routeHistoryLayer);

            let idx = 0;
            if (historyPlaybackTimer) clearInterval(historyPlaybackTimer);

            historyPlaybackTimer = setInterval(() => {
                idx++;
                if (idx >= validPuntos.length) {
                    idx = 0; // Loop or stop
                }
                const pt = validPuntos[idx];
                travelerMarker.setLatLng([Number(pt.latitud), Number(pt.longitud)]);
            }, 500);
        }
    }

    function clearRouteHistory() {
        if (historyPlaybackTimer) {
            clearInterval(historyPlaybackTimer);
            historyPlaybackTimer = null;
        }
        if (routeHistoryLayer) {
            routeHistoryLayer.clearLayers();
        }
    }

    // Rutas de Trabajo (Corte o Reconexión)
    function showRutaTrabajo(ruta) {
        if (!map || !ruta || !ruta.puntos || ruta.puntos.length === 0) return;
        ensureLayers();
        clearRutaTrabajo();
        clearOptimizedRoute();

        const puntos = [...ruta.puntos].sort((a, b) => (a.orden || 0) - (b.orden || 0));
        let latlngs = [];
        try {
            const feature = JSON.parse(ruta.geometriaRutaGeoJson || '{}');
            if (feature.geometry?.type === 'LineString')
                latlngs = feature.geometry.coordinates.map(c => [c[1], c[0]]);
        } catch (error) { console.warn('Geometría de ruta no disponible', error); }
        if (latlngs.length < 2) {
            latlngs = puntos
                .filter(p => Number.isFinite(Number(p.latitud)) && Number.isFinite(Number(p.longitud)))
                .map(p => [Number(p.latitud), Number(p.longitud)]);
        }

        const esCorte = (ruta.tipo || '').toLowerCase().includes('corte');
        const colorRuta = esCorte ? '#dc2626' : '#2563eb';

        if (latlngs.length >= 2) {
            L.polyline(latlngs, {
                color: '#ffffff',
                weight: 8,
                opacity: 0.9,
                lineCap: 'round',
                lineJoin: 'round'
            }).addTo(rutasTrabajoLayer);
        }

        // Trazado de conexión de la misión sobre red vial
        const polyline = latlngs.length >= 2 ? L.polyline(latlngs, {
            color: colorRuta,
            weight: 4.5,
            opacity: 0.95,
            lineCap: 'round',
            lineJoin: 'round'
        }).addTo(rutasTrabajoLayer) : null;

        puntos.forEach((p, idx) => {
            const completado = p.estado === 'Completado' || p.estado === 'Ejecutado';
            const markerClass = completado ? 'completado' : (esCorte ? 'corte' : 'reconexion');
            const iconHtml = completado 
                ? '<i class="bi bi-check-lg"></i>' 
                : `<span style="font-weight:700;">${p.orden || (idx + 1)}</span>`;

            const icon = L.divIcon({
                className: 'mission-div-icon',
                html: `<div class="mission-point-marker ${markerClass}">${iconHtml}</div>`,
                iconSize: [30, 30],
                iconAnchor: [15, 15]
            });

            const marker = L.marker([p.latitud, p.longitud], { icon }).addTo(rutasTrabajoLayer);
            marker.bindPopup(`
                <div style="font-family:sans-serif; min-width:200px;">
                    <div style="display:flex; justify-content:space-between; align-items:center; margin-bottom:4px;">
                        <span style="font-weight:700; color:#202124;">Objetivo #${p.orden || (idx + 1)}</span>
                        <span style="font-size:0.75rem; padding:1px 6px; border-radius:4px; background:${completado ? '#e6f4ea' : '#fce8e6'}; color:${completado ? '#137333' : '#c5221f'}; font-weight:600;">
                            ${esc(p.estado || 'Pendiente')}
                        </span>
                    </div>
                    <div style="font-size:0.82rem; margin-bottom:4px;"><strong>${esc(p.titular || 'Titular no asignado')}</strong></div>
                    <div style="font-size:0.78rem; color:#5f6368; display:grid; gap:2px;">
                        <div><svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" style="vertical-align:middle; margin-right:4px;"><path d="M3 9l9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"></path></svg> Lote: ${esc(p.lote || '—')}</div>
                        <div><svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="#1a73e8" stroke-width="2" style="vertical-align:middle; margin-right:4px;"><path d="M12 2.69l5.66 5.66a8 8 0 1 1-11.31 0z"></path></svg> Suministro: ${esc(p.codigoSuministro || '—')}</div>
                        ${p.montoDeuda ? `<div style="color:#c5221f; font-weight:600;"><svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="#c5221f" stroke-width="2" style="vertical-align:middle; margin-right:4px;"><circle cx="12" cy="12" r="10"></circle><path d="M12 6v12M8 10h8M8 14h6"></path></svg> Deuda: Bs. ${Number(p.montoDeuda).toFixed(2)}</div>` : ''}
                        ${p.direccion ? `<div><svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" style="vertical-align:middle; margin-right:4px;"><path d="M21 10c0 7-9 13-9 13s-9-6-9-13a9 9 0 0 1 18 0z"></path><circle cx="12" cy="10" r="3"></circle></svg> ${esc(p.direccion)}</div>` : ''}
                    </div>
                </div>
            `);
        });

        map.fitBounds(polyline ? polyline.getBounds() : L.latLngBounds(puntos.map(p => [p.latitud, p.longitud])), { padding: [60, 60] });
    }

    function clearRutaTrabajo() {
        if (rutasTrabajoLayer) {
            rutasTrabajoLayer.clearLayers();
        }
    }

    function downloadFile(filename, base64Data, contentType) {
        try {
            const byteCharacters = atob(base64Data);
            const byteNumbers = new Array(byteCharacters.length);
            for (let i = 0; i < byteCharacters.length; i++) {
                byteNumbers[i] = byteCharacters.charCodeAt(i);
            }
            const byteArray = new Uint8Array(byteNumbers);
            const blob = new Blob([byteArray], { type: contentType || 'application/pdf' });
            const url = URL.createObjectURL(blob);
            const a = document.createElement('a');
            a.style.display = 'none';
            a.href = url;
            a.download = filename;
            document.body.appendChild(a);
            a.click();
            setTimeout(() => {
                document.body.removeChild(a);
                URL.revokeObjectURL(url);
            }, 300);
        } catch (e) {
            console.error("Error al descargar archivo blob:", e);
        }
    }

    // RF-WEB-03: Alternancia de Mapa Base (OSM, Google Híbrido, Esri Satélite, CartoDB Dark)
    function setBasemap(mode) {
        if (!map) return;
        currentBasemap = mode;
        [osmTileLayer, googleHybridLayer, esriSatLayer, cartoDarkLayer].forEach(l => {
            if (l && map.hasLayer(l)) map.removeLayer(l);
        });
        if (mode === 'satellite' || mode === 'google' || mode === 'hibrido') {
            if (googleHybridLayer) googleHybridLayer.addTo(map);
        } else if (mode === 'esri') {
            if (esriSatLayer) esriSatLayer.addTo(map);
        } else if (mode === 'dark') {
            if (cartoDarkLayer) cartoDarkLayer.addTo(map);
        } else {
            if (osmTileLayer) osmTileLayer.addTo(map);
        }
    }

    function downloadTextFile(filename, textContent, contentType = 'text/plain;charset=utf-8') {
        try {
            const blob = new Blob([textContent], { type: contentType });
            const url = URL.createObjectURL(blob);
            const a = document.createElement('a');
            a.style.display = 'none';
            a.href = url;
            a.download = filename;
            document.body.appendChild(a);
            a.click();
            setTimeout(() => {
                document.body.removeChild(a);
                URL.revokeObjectURL(url);
            }, 300);
        } catch (e) {
            console.error('Error descargando archivo de texto:', e);
        }
    }

    // ── SIG VECTOR STUDIO WEB: Dibujo, Edición de Vértices y Selección por Cuadro ──

    function editorColorFor(mode) {
        if (mode === 'draw_manzana') return '#dc2626';
        if (mode === 'draw_lote') return '#0284c7';
        if (mode === 'draw_via') return '#9333ea';
        if (mode === 'draw_point') return '#f59e0b';
        return '#10b981';
    }

    function targetRef() {
        return editorCallbackRef || dotNetRef;
    }

    function notifyVertexCount() {
        const ref = targetRef();
        if (ref) {
            try { ref.invokeMethodAsync('OnEditorVertexCountChanged', drawPoints.length); } catch (_) {}
        }
    }

    function setEditorMode(mode, callbackRef) {
        if (callbackRef) editorCallbackRef = callbackRef;
        cancelVectorDrawing(false);
        stopVertexEditing();
        editorMode = mode || 'navigate';

        const mapEl = $('map');
        if (mapEl) {
            mapEl.style.cursor = (editorMode === 'navigate') ? '' :
                (editorMode === 'edit_vertices' ? 'pointer' : 'crosshair');
        }

        if (map) {
            if (editorMode === 'delete_box') {
                map.dragging.disable();
            } else {
                map.dragging.enable();
            }

            if (editorMode === 'draw_manzana' || editorMode === 'draw_lote' || editorMode === 'draw_via') {
                map.doubleClickZoom.disable();
            } else {
                map.doubleClickZoom.enable();
            }
        }

        if (editorMode === 'edit_vertices' && selectedFeature && selectedLayer && selectedId != null) {
            startVertexEditingSelected();
        }
    }

    function pickCoordinatesOnMap(callbackRef) {
        pickCallbackRef = callbackRef || editorCallbackRef || dotNetRef;
        setEditorMode('pick_coords', editorCallbackRef);
    }

    function setPickedPin(lat, lng, label = 'Ubicación Seleccionada') {
        if (!map) return;
        clearPickedPin();
        const icon = L.divIcon({
            className: 'vector-picked-pin',
            html: `<div style="background:#059669; color:#ffffff; padding:3px 9px; border-radius:999px; font-weight:700; font-size:11px; border:2px solid #ffffff; box-shadow:0 3px 10px rgba(0,0,0,0.35); white-space:nowrap;"><i class="bi bi-geo-alt-fill me-1"></i>${esc(label)}</div>`,
            iconSize: [145, 26],
            iconAnchor: [72, 26]
        });
        pickedPinMarker = L.marker([lat, lng], { icon, pane: 'editorPane' }).addTo(map);
    }

    function clearPickedPin() {
        if (pickedPinMarker && map) {
            map.removeLayer(pickedPinMarker);
            pickedPinMarker = null;
        }
    }

    function cancelVectorDrawing(resetToNavigate = true) {
        drawPoints = [];
        if (drawPreviewShape && map) { map.removeLayer(drawPreviewShape); drawPreviewShape = null; }
        if (drawGuideLine && map) { map.removeLayer(drawGuideLine); drawGuideLine = null; }
        drawVertexMarkers.forEach(m => { if (map) map.removeLayer(m); });
        drawVertexMarkers = [];
        boxStartLatLng = null;
        if (boxSelectionRect && map) { map.removeLayer(boxSelectionRect); boxSelectionRect = null; }
        notifyVertexCount();
        if (resetToNavigate) {
            editorMode = 'navigate';
            const mapEl = $('map');
            if (mapEl) mapEl.style.cursor = '';
            if (map) {
                map.dragging.enable();
                map.doubleClickZoom.enable();
            }
            const ref = targetRef();
            if (ref) {
                try { ref.invokeMethodAsync('OnEditorModeResetFromMap'); } catch (_) {}
            }
        }
    }

    function updateDrawPreview() {
        if (!map) return;
        if (drawPreviewShape) {
            map.removeLayer(drawPreviewShape);
            drawPreviewShape = null;
        }
        const color = editorColorFor(editorMode);
        const isPoly = editorMode === 'draw_manzana' || editorMode === 'draw_lote';

        if (isPoly && drawPoints.length >= 3) {
            drawPreviewShape = L.polygon(drawPoints, {
                pane: 'editorPane',
                color: color,
                weight: 2.5,
                fillColor: color,
                fillOpacity: 0.22,
                interactive: false
            }).addTo(map);
        } else if (drawPoints.length >= 2) {
            drawPreviewShape = L.polyline(drawPoints, {
                pane: 'editorPane',
                color: color,
                weight: 3,
                interactive: false
            }).addTo(map);
        }
    }

    function handleEditorClick(e) {
        if (!map) return;
        const lat = e.latlng.lat;
        const lng = e.latlng.lng;

        if (editorMode === 'pick_coords') {
            setPickedPin(lat, lng, `${lat.toFixed(5)}, ${lng.toFixed(5)}`);
            const cb = pickCallbackRef || targetRef();
            cancelVectorDrawing(true);
            if (cb) {
                try { cb.invokeMethodAsync('OnCoordinatesPickedFromMap', lat, lng); } catch (_) {}
            }
            return;
        }

        if (editorMode === 'draw_point') {
            const ref = targetRef();
            cancelVectorDrawing(true);
            if (ref) {
                try {
                    ref.invokeMethodAsync('OnVectorDrawnFromMap', 'codigosfijos', 'Point', JSON.stringify([lng, lat]));
                } catch (err) { console.error(err); }
            }
            return;
        }

        if (editorMode === 'draw_manzana' || editorMode === 'draw_lote' || editorMode === 'draw_via') {
            // Evitar vértice duplicado por segundo clic de un doble clic
            if (drawPoints.length > 0) {
                const prev = drawPoints[drawPoints.length - 1];
                if (map.latLngToContainerPoint(prev).distanceTo(map.latLngToContainerPoint(e.latlng)) < 4) {
                    return;
                }
            }

            drawPoints.push(e.latlng);
            const color = editorColorFor(editorMode);
            const vm = L.circleMarker(e.latlng, {
                pane: 'editorPane',
                radius: 5,
                color: '#ffffff',
                fillColor: color,
                fillOpacity: 1,
                weight: 2,
                interactive: false
            }).addTo(map);
            drawVertexMarkers.push(vm);
            updateDrawPreview();
            notifyVertexCount();
        }
    }

    function handleEditorMouseMove(e) {
        if (!map) return;
        if ((editorMode === 'draw_manzana' || editorMode === 'draw_lote' || editorMode === 'draw_via') && drawPoints.length > 0) {
            const last = drawPoints[drawPoints.length - 1];
            const color = editorColorFor(editorMode);
            const guidePts = (editorMode === 'draw_manzana' || editorMode === 'draw_lote') && drawPoints.length >= 2
                ? [last, e.latlng, drawPoints[0]]
                : [last, e.latlng];
            if (!drawGuideLine) {
                drawGuideLine = L.polyline(guidePts, {
                    pane: 'editorPane',
                    color: color,
                    weight: 2,
                    dashArray: '5, 5',
                    interactive: false
                }).addTo(map);
            } else {
                drawGuideLine.setLatLngs(guidePts);
            }
        } else if (editorMode === 'delete_box' && boxStartLatLng) {
            const b = L.latLngBounds(boxStartLatLng, e.latlng);
            if (!boxSelectionRect) {
                boxSelectionRect = L.rectangle(b, {
                    pane: 'editorPane',
                    color: '#dc2626',
                    weight: 2,
                    dashArray: '5, 5',
                    fillColor: '#ef4444',
                    fillOpacity: 0.22,
                    interactive: false
                }).addTo(map);
            } else {
                boxSelectionRect.setBounds(b);
            }
        }
    }

    function handleEditorMouseDown(e) {
        if (editorMode === 'delete_box') {
            boxStartLatLng = e.latlng;
            if (boxSelectionRect && map) {
                map.removeLayer(boxSelectionRect);
                boxSelectionRect = null;
            }
        }
    }

    function handleEditorMouseUp(e) {
        if (editorMode === 'delete_box' && boxStartLatLng) {
            const b = L.latLngBounds(boxStartLatLng, e.latlng);
            boxStartLatLng = null;
            const minLon = Math.min(b.getWest(), b.getEast());
            const maxLon = Math.max(b.getWest(), b.getEast());
            const minLat = Math.min(b.getSouth(), b.getNorth());
            const maxLat = Math.max(b.getSouth(), b.getNorth());

            const ref = targetRef();
            cancelVectorDrawing(true);
            if (Math.abs(maxLon - minLon) > 0.00003 && Math.abs(maxLat - minLat) > 0.00003 && ref) {
                try {
                    ref.invokeMethodAsync('OnVectorDeleteBoxFromMap', minLon, minLat, maxLon, maxLat);
                } catch (_) {}
            }
        }
    }

    function handleEditorDblClick(e) {
        if (editorMode === 'draw_manzana' || editorMode === 'draw_lote' || editorMode === 'draw_via') {
            L.DomEvent.stopPropagation(e);
            finishVectorDrawing();
        }
    }

    function undoEditorVertex() {
        if (drawPoints.length === 0) return;
        drawPoints.pop();
        const lastMarker = drawVertexMarkers.pop();
        if (lastMarker && map) map.removeLayer(lastMarker);
        if (drawPoints.length === 0 && drawGuideLine && map) {
            map.removeLayer(drawGuideLine);
            drawGuideLine = null;
        }
        updateDrawPreview();
        notifyVertexCount();
    }

    function finishVectorDrawing() {
        const mode = editorMode;
        const ref = targetRef();
        if (mode === 'draw_manzana' || mode === 'draw_lote') {
            if (drawPoints.length < 3) return false;
            const layerKey = mode === 'draw_manzana' ? 'manzanas' : 'lotes';
            const ring = drawPoints.map(p => [Number(p.lng.toFixed(7)), Number(p.lat.toFixed(7))]);
            ring.push([ring[0][0], ring[0][1]]);
            cancelVectorDrawing(true);
            if (ref) {
                try { ref.invokeMethodAsync('OnVectorDrawnFromMap', layerKey, 'Polygon', JSON.stringify([ring])); } catch (_) {}
            }
            return true;
        }
        if (mode === 'draw_via') {
            if (drawPoints.length < 2) return false;
            const pts = drawPoints.map(p => [Number(p.lng.toFixed(7)), Number(p.lat.toFixed(7))]);
            cancelVectorDrawing(true);
            if (ref) {
                try { ref.invokeMethodAsync('OnVectorDrawnFromMap', 'vias', 'LineString', JSON.stringify(pts)); } catch (_) {}
            }
            return true;
        }
        return false;
    }

    function handleEditorKeyDown(e) {
        const tag = (e.target && e.target.tagName) ? e.target.tagName.toUpperCase() : '';
        if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || (e.target && e.target.isContentEditable)) {
            return;
        }
        if (editorMode === 'draw_manzana' || editorMode === 'draw_lote' || editorMode === 'draw_via') {
            if (e.key === 'Enter') {
                e.preventDefault();
                finishVectorDrawing();
            } else if (e.key === 'Backspace' || (e.key.toLowerCase() === 'z' && (e.ctrlKey || e.metaKey))) {
                e.preventDefault();
                undoEditorVertex();
            } else if (e.key === 'Escape') {
                e.preventDefault();
                cancelVectorDrawing(true);
            }
        } else if (editorMode !== 'navigate' && e.key === 'Escape') {
            e.preventDefault();
            stopVertexEditing();
            cancelVectorDrawing(true);
        }
    }

    function stopVertexEditing() {
        editHandles.forEach(h => { if (map) map.removeLayer(h); });
        editHandles = [];
        if (editPreviewLayer && map) {
            map.removeLayer(editPreviewLayer);
            editPreviewLayer = null;
        }
    }

    function startVertexEditingSelected() {
        stopVertexEditing();
        if (!map || !selectedFeature || !selectedFeature.geometry || !selectedLayer || selectedId == null) return false;

        const geom = selectedFeature.geometry;
        const gType = geom.type;
        const layerKey = selectedLayer;
        const featId = Number(selectedId);
        const ref = targetRef();

        const makeHandleIcon = (color = '#0284c7', size = 14) => L.divIcon({
            className: 'vector-vertex-handle',
            html: `<div style="width:${size}px; height:${size}px; border-radius:50%; background:${color}; border:2px solid #ffffff; box-shadow:0 2px 6px rgba(0,0,0,0.45); cursor:grab;"></div>`,
            iconSize: [size, size],
            iconAnchor: [size / 2, size / 2]
        });

        if (gType === 'Point' && Array.isArray(geom.coordinates) && geom.coordinates.length >= 2) {
            const ll = L.latLng(geom.coordinates[1], geom.coordinates[0]);
            const marker = L.marker(ll, { draggable: true, icon: makeHandleIcon('#10b981', 18), pane: 'editorPane' }).addTo(map);
            marker.bindTooltip('Arrastra para reubicar este suministro', { direction: 'top' });
            marker.on('dragend', () => {
                const pos = marker.getLatLng();
                const coords = [Number(pos.lng.toFixed(7)), Number(pos.lat.toFixed(7))];
                selectedFeature.geometry.coordinates = coords;
                if (ref) {
                    try { ref.invokeMethodAsync('OnVectorGeometryEditedFromMap', layerKey, featId, 'Point', JSON.stringify(coords)); } catch (_) {}
                }
            });
            editHandles.push(marker);
            return true;
        }

        if (gType === 'LineString' && Array.isArray(geom.coordinates)) {
            const latlngs = geom.coordinates.map(c => L.latLng(c[1], c[0]));
            editPreviewLayer = L.polyline(latlngs, { pane: 'editorPane', color: '#f43f5e', weight: 3.5, dashArray: '4, 4', interactive: false }).addTo(map);

            latlngs.forEach((ll, idx) => {
                const handle = L.marker(ll, { draggable: true, icon: makeHandleIcon('#9333ea', 14), pane: 'editorPane' }).addTo(map);
                handle.on('drag', () => {
                    latlngs[idx] = handle.getLatLng();
                    if (editPreviewLayer) editPreviewLayer.setLatLngs(latlngs);
                });
                handle.on('dragend', () => {
                    latlngs[idx] = handle.getLatLng();
                    const coords = latlngs.map(p => [Number(p.lng.toFixed(7)), Number(p.lat.toFixed(7))]);
                    selectedFeature.geometry.coordinates = coords;
                    if (ref) {
                        try { ref.invokeMethodAsync('OnVectorGeometryEditedFromMap', layerKey, featId, 'LineString', JSON.stringify(coords)); } catch (_) {}
                    }
                });
                editHandles.push(handle);
            });
            return true;
        }

        if ((gType === 'Polygon' || gType === 'MultiPolygon') && Array.isArray(geom.coordinates)) {
            const rawRing = gType === 'Polygon' ? geom.coordinates[0] : (geom.coordinates[0] && geom.coordinates[0][0]);
            if (!Array.isArray(rawRing) || rawRing.length < 3) return false;

            let uniquePts = rawRing.map(c => L.latLng(c[1], c[0]));
            if (uniquePts.length > 3) {
                const f = uniquePts[0], l = uniquePts[uniquePts.length - 1];
                if (Math.abs(f.lat - l.lat) < 1e-8 && Math.abs(f.lng - l.lng) < 1e-8) {
                    uniquePts = uniquePts.slice(0, uniquePts.length - 1);
                }
            }

            editPreviewLayer = L.polygon(uniquePts, { pane: 'editorPane', color: '#f43f5e', weight: 3, fillColor: '#fb7185', fillOpacity: 0.25, dashArray: '4, 4', interactive: false }).addTo(map);

            uniquePts.forEach((ll, idx) => {
                const handle = L.marker(ll, { draggable: true, icon: makeHandleIcon('#0284c7', 14), pane: 'editorPane' }).addTo(map);
                handle.on('drag', () => {
                    uniquePts[idx] = handle.getLatLng();
                    if (editPreviewLayer) editPreviewLayer.setLatLngs(uniquePts);
                });
                handle.on('dragend', () => {
                    uniquePts[idx] = handle.getLatLng();
                    const ring = uniquePts.map(p => [Number(p.lng.toFixed(7)), Number(p.lat.toFixed(7))]);
                    ring.push([ring[0][0], ring[0][1]]);
                    if (gType === 'Polygon') selectedFeature.geometry.coordinates = [ring];
                    if (ref) {
                        try { ref.invokeMethodAsync('OnVectorGeometryEditedFromMap', layerKey, featId, 'Polygon', JSON.stringify([ring])); } catch (_) {}
                    }
                });
                editHandles.push(handle);
            });
            return true;
        }
        return false;
    }

    // RF-WEB-04: Selección interactiva del punto de partida inicial de la cuadrilla mediante clic directo
    function enableDeparturePointSelection(callbackRef) {
        isSelectingDeparturePoint = true;
        departureDotNetCallback = callbackRef;
        const mapEl = $('map');
        if (mapEl) mapEl.style.cursor = 'crosshair';
    }

    function cancelDeparturePointSelection() {
        isSelectingDeparturePoint = false;
        const mapEl = $('map');
        if (mapEl) mapEl.style.cursor = '';
    }

    function setDeparturePoint(lat, lng, label = 'Punto de Partida (Base)') {
        if (!map) return;
        if (departureMarker) map.removeLayer(departureMarker);

        const icon = L.divIcon({
            className: 'departure-marker-wrapper',
            html: `<div style="background:#16a34a; color:#ffffff; padding:4px 9px; border-radius:20px; font-weight:700; font-size:12px; box-shadow:0 3px 8px rgba(0,0,0,0.4); display:flex; align-items:center; gap:5px; border:2px solid #ffffff;"><span>🏁</span><span>Partida</span></div>`,
            iconSize: [85, 30],
            iconAnchor: [42, 30]
        });

        departureMarker = L.marker([lat, lng], { icon, zIndexOffset: 950 }).addTo(map);
        departureMarker.bindTooltip(label, { permanent: false, direction: 'top' });
        safeFlyTo([lat, lng], Math.max(map.getZoom(), 16), { animate: true, duration: 0.8 });
    }

    // RF-WEB-05: Renderizado de Ruta Topológica Optimizada con Dijkstra sobre Ejes Viales
    function renderOptimizedDijkstraRoute(geoJsonObj, stops) {
        if (!map) return;
        clearOptimizedRoute();

        if (geoJsonObj) {
            const parsed = typeof geoJsonObj === 'string' ? JSON.parse(geoJsonObj) : geoJsonObj;
            currentDijkstraLayer = L.geoJSON(parsed, {
                style: {
                    color: '#2563eb',
                    weight: 5,
                    opacity: 0.85
                }
            }).addTo(map);
        }

        if (Array.isArray(stops) && stops.length > 0) {
            stops.forEach(st => {
                const icon = L.divIcon({
                    className: 'route-stop-wrapper',
                    html: `<div style="background:#dc2626; color:#ffffff; width:26px; height:26px; border-radius:50%; display:grid; place-items:center; font-weight:700; font-size:11px; border:2px solid #ffffff; box-shadow:0 2px 5px rgba(0,0,0,0.4);">${st.orden || 1}</div>`,
                    iconSize: [26, 26],
                    iconAnchor: [13, 13]
                });
                const m = L.marker([st.latitud, st.longitud], { icon, zIndexOffset: 900 }).addTo(map);
                m.bindTooltip(`<b>Parada #${st.orden || 1}</b><br>${esc(st.titular || st.codigoSuministro || '')}<br><small>${esc(st.direccion || '')}</small>`, { direction: 'top' });
                routeStopMarkers.push(m);
            });
        }

        if (currentDijkstraLayer && currentDijkstraLayer.getBounds().isValid()) {
            map.fitBounds(currentDijkstraLayer.getBounds().pad(0.12));
        }
    }

    function clearOptimizedRoute() {
        if (currentDijkstraLayer && map) {
            map.removeLayer(currentDijkstraLayer);
            currentDijkstraLayer = null;
        }
        if (departureMarker && map) {
            map.removeLayer(departureMarker);
            departureMarker = null;
        }
        routeStopMarkers.forEach(m => map && map.removeLayer(m));
        routeStopMarkers = [];
    }

    // RF-WEB-03: Navegación espacial con control de inclinación y rotación (WebGL 3D Nativo)
    function toggle3DTilt(forceState) {
        if (window.arquisWebGL) {
            is3DTiltActive = window.arquisWebGL.toggle3D(forceState);
            return is3DTiltActive;
        }

        is3DTiltActive = typeof forceState === 'boolean' ? forceState : !is3DTiltActive;
        const pane = document.querySelector('.leaflet-map-pane');
        if (pane) {
            if (is3DTiltActive) {
                pane.style.transform = 'perspective(900px) rotateX(28deg)';
                pane.style.transformOrigin = 'center 80%';
                pane.style.transition = 'transform 0.5s cubic-bezier(0.4, 0, 0.2, 1)';
            } else {
                pane.style.transform = '';
            }
        }
        return is3DTiltActive;
    }

    // Destrucción limpia del mapa para navegación entre componentes SPA
    function destroy() {
        if (resizeObserver) {
            try { resizeObserver.disconnect(); } catch (_) {}
            resizeObserver = null;
        }
        if (windowResizeHandler) {
            window.removeEventListener('resize', windowResizeHandler);
            windowResizeHandler = null;
        }
        if (editorKeyHandler) {
            window.removeEventListener('keydown', editorKeyHandler);
            editorKeyHandler = null;
        }
        stopVertexEditing();
        clearPickedPin();
        if (historyPlaybackTimer) {
            clearInterval(historyPlaybackTimer);
            historyPlaybackTimer = null;
        }
        if (map) {
            try {
                map.remove();
            } catch (_) {}
            map = null;
        }
        layerState.clear();
        operariosLayer = null;
        routeHistoryLayer = null;
        rutasTrabajoLayer = null;
        operarioMarkers.clear();
        departureMarker = null;
        currentDijkstraLayer = null;
        routeStopMarkers = [];
    }

    function invalidateSize() {
        if (!map) return;
        try {
            map.invalidateSize(false);
            setTimeout(() => { if (map) map.invalidateSize(); }, 60);
            setTimeout(() => { if (map) map.invalidateSize(); }, 200);
        } catch (_) {}
    }

    return {
        refreshVisibleLayers,
        init,
        destroy,
        invalidateSize,
        highlightFeature,
        clearHighlight: clearSelectionGraphics,
        flyToBbox,
        setWaterFilter,
        setLayerVisibility,
        centerOnCoords,
        updateOperarioMarker,
        removeOperarioMarker,
        clearOperarioMarkers,
        showRouteHistory,
        clearRouteHistory,
        showRutaTrabajo,
        clearRutaTrabajo,
        downloadFile,
        setBasemap,
        enableDeparturePointSelection,
        cancelDeparturePointSelection,
        setDeparturePoint,
        renderOptimizedDijkstraRoute,
        clearOptimizedRoute,
        toggle3DTilt,
        setEditorMode,
        finishVectorDrawing,
        undoEditorVertex,
        cancelVectorDrawing,
        startVertexEditingSelected,
        stopVertexEditing,
        pickCoordinatesOnMap,
        setPickedPin,
        clearPickedPin,
        downloadTextFile
    };
})();

// Compatibilidad con invocaciones antiguas
window.mapInterop = {
    flyToBbox: (b) => window.arquis?.flyToBbox?.(b),
    initializeMap: () => {},
    updateLayer: () => {},
    removeLayer: () => {}
};
