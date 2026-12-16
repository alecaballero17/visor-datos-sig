import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter_dotenv/flutter_dotenv.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:movil/modules/mapa/services/lectura_ocr_service.dart';
import 'package:movil/modules/mapa/services/tracking_gps_service.dart';
import 'package:movil/modules/mapa/views/widgets/formulario_cierre_orden_modal.dart';

class _FakeLecturaOcrService extends LecturaOcrService {
  final ResultadoLecturaOcr respuesta;
  int llamadas = 0;

  _FakeLecturaOcrService(this.respuesta);

  @override
  Future<ResultadoLecturaOcr> extraerLecturaDesdeArchivo(File archivo) async {
    llamadas++;
    return respuesta;
  }
}

void main() {
  group('ResultadoLecturaOcr', () {
    test('parsea lectura numérica y formatea decimales sin ceros sobrantes', () {
      final r = ResultadoLecturaOcr.fromJson({
        'detectada': true,
        'lectura': 482.500,
        'textoDetectado': '00482.50',
        'confianza': 'alta',
        'observacion': 'Lectura clara.',
      });

      expect(r.detectada, isTrue);
      expect(r.lectura, 482.5);
      expect(r.lecturaFormateada, '482.5');
      expect(r.confianza, 'alta');
    });

    test('formatea enteros sin punto decimal y rechaza negativos', () {
      final entero = ResultadoLecturaOcr.fromJson({
        'detectada': true,
        'lectura': '00125,0',
        'confianza': 'media',
      });
      expect(entero.detectada, isTrue);
      expect(entero.lecturaFormateada, '125');

      final negativo = ResultadoLecturaOcr.fromJson({
        'detectada': true,
        'lectura': -5,
        'confianza': 'alta',
      });
      expect(negativo.detectada, isFalse);
      expect(negativo.lectura, isNull);
    });
  });

  group('FormularioCierreOrdenModal OCR automático', () {
    late File fotoTemporal;

    setUp(() async {
      dotenv.loadFromString(envString: 'API_URL_LOCAL=http://localhost:5080/api');
      final dir = await Directory.systemTemp.createTemp('arquis_ocr_test_');
      fotoTemporal = File('${dir.path}/medidor.jpg');
      // 1x1 PNG mínimo válido para que Image.file renderice sin errores en test.
      await fotoTemporal.writeAsBytes(const <int>[
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D,
        0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4, 0x89, 0x00, 0x00, 0x00,
        0x0A, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49,
        0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
      ]);
      addTearDown(() async {
        if (await dir.exists()) {
          await dir.delete(recursive: true);
        }
      });
    });

    testWidgets('autocompleta la lectura del medidor al tomar la foto', (
      tester,
    ) async {
      final tracking = TrackingGpsService();
      tracking.isSimulacionActiva = true;
      addTearDown(tracking.limpiarSesion);

      final fakeOcr = _FakeLecturaOcrService(
        const ResultadoLecturaOcr(
          detectada: true,
          lectura: 482.5,
          textoDetectado: '00482.5',
          confianza: 'alta',
          observacion: 'OK',
        ),
      );

      await tester.pumpWidget(
        MaterialApp(
          home: Scaffold(
            body: FormularioCierreOrdenModal(
              rutaActiva: const {'id': 1, 'tipo': 'Corte'},
              objetivoActual: const {
                'id': 2,
                'latitud': -16.397,
                'longitud': -60.96,
              },
              ocrService: fakeOcr,
              capturarFotoOverride: () async => fotoTemporal,
            ),
          ),
        ),
      );

      final botonFoto = find.text('Tomar fotografía del medidor');
      await tester.ensureVisible(botonFoto);
      await tester.tap(botonFoto);
      await tester.pumpAndSettle();

      expect(fakeOcr.llamadas, 1);
      final textField = tester.widget<TextField>(find.byType(TextField).first);
      expect(textField.controller?.text, '482.5');
      expect(
        find.textContaining('Lectura detectada automáticamente (confianza alta)'),
        findsOneWidget,
      );
    });

    testWidgets('si falla el OCR muestra aviso y permite ingreso manual', (
      tester,
    ) async {
      final tracking = TrackingGpsService();
      tracking.isSimulacionActiva = true;
      addTearDown(tracking.limpiarSesion);

      final fakeOcr = _FakeLecturaOcrService(
        const ResultadoLecturaOcr(
          detectada: false,
          error: 'GEMINI_API_KEY no configurada.',
        ),
      );

      await tester.pumpWidget(
        MaterialApp(
          home: Scaffold(
            body: FormularioCierreOrdenModal(
              rutaActiva: const {'id': 1, 'tipo': 'Corte'},
              objetivoActual: const {
                'id': 2,
                'latitud': -16.397,
                'longitud': -60.96,
              },
              ocrService: fakeOcr,
              capturarFotoOverride: () async => fotoTemporal,
            ),
          ),
        ),
      );

      final botonFoto = find.text('Tomar fotografía del medidor');
      await tester.ensureVisible(botonFoto);
      await tester.tap(botonFoto);
      await tester.pumpAndSettle();

      expect(fakeOcr.llamadas, 1);
      expect(
        find.textContaining('Puede ingresar la lectura manualmente.'),
        findsOneWidget,
      );
      final textField = tester.widget<TextField>(find.byType(TextField).first);
      expect(textField.controller?.text, isEmpty);
    });
  });
}
