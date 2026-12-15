using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Arquis.Backend.Services;

public sealed class LecturaMedidorOcrService
{
    private const int MaxImagenBytes = 8 * 1024 * 1024;
    private const string ModeloPorDefecto = "gemini-3.5-flash-lite";

    private static readonly HashSet<string> MimeTypesPermitidos = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/jpg",
        "image/png",
        "image/webp"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;
    private readonly ILogger<LecturaMedidorOcrService> _logger;

    public LecturaMedidorOcrService(
        HttpClient httpClient,
        IConfiguration configuration,
        ILogger<LecturaMedidorOcrService> logger)
    {
        _httpClient = httpClient;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<ResultadoLecturaOcr> ExtraerLecturaAsync(
        string imagenBase64,
        string? mimeTypeOpcional = null,
        CancellationToken cancellationToken = default)
    {
        var apiKey = ObtenerApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new OcrConfiguracionException(
                "El reconocimiento automático de medidores no está configurado. Defina la variable de entorno GEMINI_API_KEY o Gemini:ApiKey en el backend.");
        }

        var (mimeType, base64Limpio) = PrepararImagen(imagenBase64, mimeTypeOpcional);
        var model = ObtenerModelo();

        var endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent";

        var payload = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new
                        {
                            text = "Analiza esta fotografía de un medidor de agua potable y extrae únicamente la lectura actual de consumo en metros cúbicos (m³). " +
                                   "Reglas: " +
                                   "1) Los dígitos negros representan la parte entera y los dígitos rojos (si son legibles en el odómetro) representan la parte decimal. " +
                                   "2) Ignora números de serie, códigos de barras, marcas, años, diámetros (DN15), caudal (Q3) o fechas impresas. " +
                                   "3) Si la imagen es un número claro de medidor digital o impreso, devuélvelo tal cual como número decimal. " +
                                   "4) Si no se distingue ninguna lectura numérica confiable, devuelve lectura=null y confianza='baja'."
                        },
                        new
                        {
                            inline_data = new
                            {
                                mime_type = mimeType,
                                data = base64Limpio
                            }
                        }
                    }
                }
            },
            generationConfig = new
            {
                temperature = 0,
                responseMimeType = "application/json",
                responseSchema = new
                {
                    type = "OBJECT",
                    properties = new
                    {
                        lectura = new { type = "NUMBER", nullable = true },
                        textoDetectado = new { type = "STRING", nullable = true },
                        confianza = new { type = "STRING", @enum = new[] { "alta", "media", "baja" } },
                        observacion = new { type = "STRING" }
                    },
                    required = new[] { "confianza", "observacion" }
                }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("x-goog-api-key", apiKey);
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload),
            Encoding.UTF8,
            "application/json");

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Tiempo de espera agotado al consultar Gemini Vision.");
            throw new OcrProveedorException("El servicio de reconocimiento tardó demasiado en responder. Puede ingresar la lectura manualmente.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Error de red al consultar Gemini Vision.");
            throw new OcrProveedorException("No se pudo conectar con el servicio de reconocimiento. Verifique la conexión a Internet del servidor.");
        }

        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Gemini Vision respondió HTTP {StatusCode}: {Body}", (int)response.StatusCode, Truncar(responseBody, 400));

            var mensaje = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    "La clave de Gemini (GEMINI_API_KEY) es inválida o no tiene permisos.",
                HttpStatusCode.NotFound =>
                    $"El modelo de Gemini configurado ('{model}') no está disponible. Actualice Gemini:Model o GEMINI_MODEL.",
                HttpStatusCode.TooManyRequests =>
                    "Se alcanzó el límite temporal de consultas de Gemini. Intente de nuevo o ingrese la lectura manualmente.",
                _ =>
                    "El servicio de reconocimiento no pudo procesar la fotografía en este momento."
            };

            throw new OcrProveedorException(mensaje);
        }

        var textoModelo = ExtraerTextoDeRespuestaGemini(responseBody);
        return ParsearRespuestaModelo(textoModelo);
    }

    internal static (string MimeType, string Base64Limpio) PrepararImagen(string imagenBase64, string? mimeTypeOpcional = null)
    {
        if (string.IsNullOrWhiteSpace(imagenBase64))
            throw new ArgumentException("Debe enviar una imagen en formato Base64.");

        var contenido = imagenBase64.Trim();
        var mime = string.IsNullOrWhiteSpace(mimeTypeOpcional) ? "image/jpeg" : mimeTypeOpcional.Trim();

        if (contenido.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var commaIndex = contenido.IndexOf(',');
            if (commaIndex < 0)
                throw new ArgumentException("El formato Data URI de la imagen no es válido.");

            var header = contenido[5..commaIndex];
            var semiIndex = header.IndexOf(';');
            var headerMime = semiIndex >= 0 ? header[..semiIndex] : header;
            if (!string.IsNullOrWhiteSpace(headerMime))
                mime = headerMime.Trim();

            contenido = contenido[(commaIndex + 1)..].Trim();
        }

        if (mime.Equals("image/jpg", StringComparison.OrdinalIgnoreCase))
            mime = "image/jpeg";

        if (!MimeTypesPermitidos.Contains(mime))
            throw new ArgumentException($"Formato de imagen no soportado ({mime}). Use JPEG, PNG o WEBP.");

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(contenido);
        }
        catch (FormatException)
        {
            throw new ArgumentException("La imagen enviada no contiene Base64 válido.");
        }

        if (bytes.Length == 0)
            throw new ArgumentException("La imagen enviada está vacía.");

        if (bytes.Length > MaxImagenBytes)
            throw new ArgumentException("La imagen excede el tamaño máximo permitido de 8 MB.");

        return (mime, contenido);
    }

    internal static string ExtraerTextoDeRespuestaGemini(string responseBody)
    {
        using var doc = JsonDocument.Parse(responseBody);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            return string.Empty;
        }

        var firstCandidate = candidates[0];
        if (!firstCandidate.TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var textElem) && textElem.ValueKind == JsonValueKind.String)
            {
                var text = textElem.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
        }

        return string.Empty;
    }

    internal static ResultadoLecturaOcr ParsearRespuestaModelo(string textoModelo)
    {
        if (string.IsNullOrWhiteSpace(textoModelo))
        {
            return new ResultadoLecturaOcr(
                Detectada: false,
                Lectura: null,
                TextoDetectado: null,
                Confianza: "baja",
                Observacion: "No se pudo interpretar ninguna lectura en la imagen.");
        }

        var limpio = LimpiarBloqueJson(textoModelo);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(limpio);
        }
        catch (JsonException)
        {
            var lecturaFallback = IntentarParsearNumeroDesdeTexto(limpio);
            return new ResultadoLecturaOcr(
                Detectada: lecturaFallback.HasValue,
                Lectura: lecturaFallback,
                TextoDetectado: lecturaFallback.HasValue ? limpio : null,
                Confianza: "baja",
                Observacion: lecturaFallback.HasValue
                    ? "Lectura inferida con baja confianza. Verifique antes de confirmar."
                    : "La respuesta del servicio de reconocimiento no tuvo un formato válido.");
        }

        using var parsedDoc = doc;
        var root = parsedDoc.RootElement;

        decimal? lectura = null;
        if (root.TryGetProperty("lectura", out var lecturaProp))
        {
            lectura = IntentarLeerDecimal(lecturaProp);
        }

        string? textoDetectado = null;
        if (root.TryGetProperty("textoDetectado", out var textoProp) && textoProp.ValueKind == JsonValueKind.String)
        {
            textoDetectado = textoProp.GetString()?.Trim();
        }

        if (!lectura.HasValue && !string.IsNullOrWhiteSpace(textoDetectado))
        {
            lectura = IntentarParsearNumeroDesdeTexto(textoDetectado);
        }

        if (lectura.HasValue && lectura.Value < 0)
        {
            lectura = null;
        }

        var confianza = "baja";
        if (root.TryGetProperty("confianza", out var confProp) && confProp.ValueKind == JsonValueKind.String)
        {
            var valorConf = confProp.GetString()?.Trim().ToLowerInvariant();
            if (valorConf is "alta" or "media" or "baja")
                confianza = valorConf;
        }

        string? observacion = null;
        if (root.TryGetProperty("observacion", out var obsProp) && obsProp.ValueKind == JsonValueKind.String)
        {
            observacion = obsProp.GetString()?.Trim();
        }

        var detectada = lectura.HasValue;
        observacion ??= detectada
            ? "Lectura detectada automáticamente. Verifique antes de confirmar."
            : "No se encontró una lectura legible en la fotografía.";

        return new ResultadoLecturaOcr(
            Detectada: detectada,
            Lectura: lectura,
            TextoDetectado: textoDetectado,
            Confianza: detectada ? confianza : "baja",
            Observacion: observacion);
    }

    private string? ObtenerApiKey()
    {
        var desdeConfig = _configuration["Gemini:ApiKey"];
        if (!string.IsNullOrWhiteSpace(desdeConfig))
            return desdeConfig.Trim();

        var desdeEnv = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        return string.IsNullOrWhiteSpace(desdeEnv) ? null : desdeEnv.Trim();
    }

    private string ObtenerModelo()
    {
        var desdeEnv = Environment.GetEnvironmentVariable("GEMINI_MODEL");
        if (!string.IsNullOrWhiteSpace(desdeEnv))
            return desdeEnv.Trim();

        var desdeConfig = _configuration["Gemini:Model"];
        return string.IsNullOrWhiteSpace(desdeConfig) ? ModeloPorDefecto : desdeConfig.Trim();
    }

    private static string LimpiarBloqueJson(string texto)
    {
        var limpio = texto.Trim();
        if (limpio.StartsWith("```", StringComparison.Ordinal))
        {
            var primeraLinea = limpio.IndexOf('\n');
            if (primeraLinea >= 0)
                limpio = limpio[(primeraLinea + 1)..];
            if (limpio.EndsWith("```", StringComparison.Ordinal))
                limpio = limpio[..^3];
        }

        return limpio.Trim();
    }

    private static decimal? IntentarLeerDecimal(JsonElement elemento)
    {
        if (elemento.ValueKind == JsonValueKind.Number && elemento.TryGetDecimal(out var numero))
            return numero;

        if (elemento.ValueKind == JsonValueKind.String)
            return IntentarParsearNumeroDesdeTexto(elemento.GetString());

        return null;
    }

    private static decimal? IntentarParsearNumeroDesdeTexto(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return null;

        var normalizado = texto.Trim().Replace(" ", string.Empty).Replace(',', '.');
        var match = Regex.Match(normalizado, @"\d+(?:\.\d+)?");
        if (!match.Success)
            return null;

        return decimal.TryParse(match.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var valor)
            ? valor
            : null;
    }

    private static string Truncar(string valor, int max) =>
        valor.Length <= max ? valor : valor[..max] + "...";
}

public sealed record ResultadoLecturaOcr(
    bool Detectada,
    decimal? Lectura,
    string? TextoDetectado,
    string Confianza,
    string Observacion);

public sealed class OcrConfiguracionException(string message) : Exception(message);

public sealed class OcrProveedorException(string message) : Exception(message);
