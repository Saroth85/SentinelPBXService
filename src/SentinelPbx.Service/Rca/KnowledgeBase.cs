using System.Text;
using System.Text.Json;

namespace SentinelPbx.Service.Rca;

public record KbEntry(string Id, string Title, string Text, float[] Embedding);
public record KbHit(string Id, string Title, string Text, double Score);

/// <summary>
/// Knowledge base locale (kb.json prodotto da tools/kb-indexer, Python).
/// Ricerca semantica: embedding della query via Ollama + cosine similarity in-process.
/// Se la KB non c'è, l'agente funziona comunque, solo senza citazioni.
/// </summary>
public class KnowledgeBase
{
    private readonly string _path, _ollamaBaseUrl, _embeddingModel;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<KnowledgeBase> _log;
    private List<KbEntry>? _entries;

    public KnowledgeBase(IConfiguration cfg, IHttpClientFactory httpFactory, ILogger<KnowledgeBase> log)
    {
        _path = cfg["Kb:Path"] ?? "kb.json";
        _ollamaBaseUrl = cfg["Kb:OllamaBaseUrl"] ?? "http://localhost:11434";
        _embeddingModel = cfg["Kb:EmbeddingModel"] ?? "nomic-embed-text";
        _httpFactory = httpFactory;
        _log = log;
    }

    public async Task<List<KbHit>> SearchAsync(string query, int topK = 3, CancellationToken ct = default)
    {
        var entries = Load();
        if (entries.Count == 0) return new List<KbHit>();

        try
        {
            var queryVec = await EmbedAsync(query, ct);
            return entries
                .Select(e => new KbHit(e.Id, e.Title, e.Text, Cosine(queryVec, e.Embedding)))
                .OrderByDescending(h => h.Score)
                .Take(topK)
                .ToList();
        }
        catch (Exception ex)
        {
            _log.LogWarning("Ricerca KB fallita: {Message}", ex.Message);
            return new List<KbHit>();
        }
    }

    private List<KbEntry> Load()
    {
        if (_entries is not null) return _entries;
        try
        {
            var path = PathResolver.Resolve(_path);
            if (!File.Exists(path))
            {
                _log.LogInformation("kb.json non trovato ({Path}): agente senza citazioni RAG", _path);
                return _entries = new List<KbEntry>();
            }
            _entries = JsonSerializer.Deserialize<List<KbEntry>>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            _log.LogInformation("Knowledge base caricata da {Path}: {Count} voci", path, _entries.Count);
        }
        catch (Exception ex)
        {
            _log.LogWarning("Caricamento KB fallito: {Message}", ex.Message);
            _entries = new List<KbEntry>();
        }
        return _entries;
    }

    private async Task<float[]> EmbedAsync(string text, CancellationToken ct)
    {
        var http = _httpFactory.CreateClient();
        var body = JsonSerializer.Serialize(new { model = _embeddingModel, prompt = text });
        var resp = await http.PostAsync($"{_ollamaBaseUrl}/api/embeddings",
            new StringContent(body, Encoding.UTF8, "application/json"), ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        return doc.RootElement.GetProperty("embedding")
            .EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
    }

    private static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb) + 1e-9);
    }
}
