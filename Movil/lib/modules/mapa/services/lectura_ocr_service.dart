import 'dart:convert';
import 'dart:io';

import 'package:dio/dio.dart';

import '../../../core/network/api_provider.dart';

class ResultadoLecturaOcr {
  final bool detectada;
  final double? lectura;
  final String? textoDetectado;
  final String confianza;
  final String? observacion;
  final String? error;

  const ResultadoLecturaOcr({
    required this.detectada,
    this.lectura,
    this.textoDetectado,
    this.confianza = 'baja',
    this.observacion,
    this.error,
  });

  factory ResultadoLecturaOcr.fromJson(Map<String, dynamic> json) {
    final rawLectura = json['lectura'];
    double? lectura;
    if (rawLectura is num && rawLectura.isFinite && rawLectura >= 0) {
      lectura = rawLectura.toDouble();
    } else if (rawLectura is String) {
      final parsed = double.tryParse(rawLectura.trim().replaceAll(',', '.'));
      if (parsed != null && parsed.isFinite && parsed >= 0) {
        lectura = parsed;
      }
    }

    final confianzaRaw = (json['confianza'] ?? 'baja').toString().toLowerCase();
    final confianza = const {'alta', 'media', 'baja'}.contains(confianzaRaw)
        ? confianzaRaw
        : 'baja';

    return ResultadoLecturaOcr(
      detectada: json['detectada'] == true && lectura != null,
      lectura: lectura,
      textoDetectado: json['textoDetectado']?.toString(),
      confianza: confianza,
      observacion: json['observacion']?.toString(),
    );
  }

  /// Devuelve la lectura formateada sin ceros decimales innecesarios.
  String? get lecturaFormateada {
    final valor = lectura;
    if (valor == null || !valor.isFinite || valor < 0) return null;
    if (valor == valor.roundToDouble()) {
      return valor.toInt().toString();
    }
    return valor
        .toStringAsFixed(3)
        .replaceFirst(RegExp(r'0+$'), '')
        .replaceFirst(RegExp(r'\.$'), '');
  }
}

class LecturaOcrService {
  final ApiProvider _api;

  LecturaOcrService({ApiProvider? apiProvider})
    : _api = apiProvider ?? ApiProvider();

  Future<ResultadoLecturaOcr> extraerLecturaDesdeArchivo(File archivo) async {
    try {
      final bytes = await archivo.readAsBytes();
      if (bytes.isEmpty) {
        return const ResultadoLecturaOcr(
          detectada: false,
          error: 'La fotografía capturada está vacía.',
        );
      }

      final dataUri = 'data:image/jpeg;base64,${base64Encode(bytes)}';
      return extraerLecturaDesdeBase64(dataUri);
    } catch (e) {
      return ResultadoLecturaOcr(
        detectada: false,
        error: 'No se pudo leer el archivo de imagen: $e',
      );
    }
  }

  Future<ResultadoLecturaOcr> extraerLecturaDesdeBase64(
    String imagenBase64, {
    String mimeType = 'image/jpeg',
  }) async {
    try {
      final res = await _api.post(
        '/ocr/lectura-medidor',
        data: {'imagenBase64': imagenBase64, 'mimeType': mimeType},
        options: Options(receiveTimeout: const Duration(seconds: 30)),
      );

      if (res is Map<String, dynamic>) {
        return ResultadoLecturaOcr.fromJson(res);
      }
      if (res is Map) {
        return ResultadoLecturaOcr.fromJson(Map<String, dynamic>.from(res));
      }

      return const ResultadoLecturaOcr(
        detectada: false,
        error: 'Respuesta inesperada del servicio de lectura automática.',
      );
    } catch (e) {
      final mensaje = e.toString().replaceFirst('Exception: ', '');
      return ResultadoLecturaOcr(detectada: false, error: mensaje);
    }
  }
}
