using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SentinelPbx.Service.Rca;

/// <summary>
/// Analista AI: riceve il bundle deterministico + estratti KB e produce un report strutturato.
/// Provider-agnostic: parla con qualunque endpoint OpenAI-compatible (Ollama di default,
/// Azure OpenAI o altro cambiando appsettings). Rigorosamente ADVISORY: legge, spiega,
/// suggerisce — non esegue mai azioni sul PBX.
/// </summary>
public class RcaAgent
{
    private readonly KnowledgeBase _kb;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<RcaAgent> _log;
    private readonly string _baseUrl, _model, _apiKey;

    // Prompt di sistema: schema JSON rigido, zero preambolo.
    private const string SystemPrompt = """
        Sei l'analista di root cause analysis di SentinelPBX, un sistema di osservabilità
        per reti di comunicazione mission-critical basate su Asterisk.
        Ricevi un INCIDENT BUNDLE (fatti raccolti deterministicamente: dati chiamata,
        eventi ARI, stato endpoint, righe CDR) ed eventuali ESTRATTI della knowledge base.

        Regole:
        - Basati SOLO sui dati del bundle. Non inventare eventi, cause o valori assenti.
        - Se i dati non bastano, dillo: categoria "sconosciuta" e confidenza bassa.
        - Rispondi SOLO con un oggetto JSON valido, senza testo prima o dopo, con schema:
        {
          "root_cause": "spiegazione sintetica della causa principale",
          "categoria": "endpoint|rete|configurazione|capacita|comportamento_utente|sconosciuta",
          "confidenza": 0.0,
          "timeline": [ { "t": "istante o offset", "evento": "cosa è successo" } ],
          "azione_suggerita": "cosa dovrebbe verificare/fare l'operatore",
          "riferimenti": [ "titolo voce KB usata, se pertinente" ]
        }
        """;

    public RcaAgent(KnowledgeBase kb, IHttpClientFactory httpFactory,
        IConfiguration cfg, ILogger<RcaAgent> log)
    {
        _kb = kb; _httpFactory = httpFactory; _log = log;
        _baseUrl = (cfg["Llm:BaseUrl"] ?? "http://localhost:11434/v1").TrimEnd('/');
        _model = cfg["Llm:Model"] ?? "qwen3:8b";
        _apiKey = cfg["Llm:ApiKey"] ?? "ollama";
    }

    public async Task<object> AnalyzeAsync(IncidentBundle bundle, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        // 1) Recupero KB mirato sulla causa osservata
        var callJson = JsonSerializer.Serialize(bundle.Call);
        var kbHits = await _kb.SearchAsync(
            $"causa fallimento chiamata SIP Asterisk {callJson}", topK: 3, ct);
        var kbText = kbHits.Count == 0
            ? "(nessun estratto disponibile)"
            : string.Join("\n---\n", kbHits.Select(h => $"[{h.Title}]\n{Truncate(h.Text, 800)}"));

        // 2) Prompt: solo fatti, schema rigido, temperatura bassa.
        //    Il bundle viene troncato a ~3000 caratteri: su un modello 4b un payload
        //    più grande satura il contesto e non lascia spazio alla risposta JSON.
        var bundleJson = JsonSerializer.Serialize(bundle, new JsonSerializerOptions { WriteIndented = true });
        var userPrompt = $"""
            INCIDENT BUNDLE (analizza e rispondi SOLO con JSON, breve e preciso):
            {Truncate(bundleJson, 3000)}

            ESTRATTI KNOWLEDGE BASE:
            {kbText}
            """;

        string content;
        try
        {
            content = await ChatAsync(userPrompt, ct);
        }
        catch (Exception ex)
        {
            sw.Stop();
            _log.LogError(ex, "Chiamata all'LLM fallita");
            return new
            {
                ok = false,
                error = $"LLM non raggiungibile o errore inferenza: {ex.Message}",
                model = _model,
                elapsedMs = sw.ElapsedMilliseconds
            };
        }
        sw.Stop();

        // 3) Parsing robusto: rimuovo <think> di qwen3 e fence markdown, poi provo
        //    prima il parse diretto e, se fallisce, estraggo il primo JSON object
        //    bilanciato dal testo (utile quando il modello aggiunge preamboli o
        //    chiude la risposta a metà lasciando testo dopo un JSON già valido).
        var cleaned = Regex.Replace(content, "<think>.*?</think>", "",
            RegexOptions.Singleline | RegexOptions.IgnoreCase).Trim();
        cleaned = Regex.Replace(cleaned, "^```(json)?|```$", "",
            RegexOptions.Multiline).Trim();

        var candidate = TryExtractJsonObject(cleaned) ?? cleaned;

        try
        {
            var report = JsonSerializer.Deserialize<JsonElement>(candidate);
            return new
            {
                ok = true,
                report,
                model = _model,
                elapsedMs = sw.ElapsedMilliseconds,
                kbUsed = kbHits.Select(h => new { h.Title, score = Math.Round(h.Score, 3) })
            };
        }
        catch (JsonException)
        {
            _log.LogWarning(
                "L'LLM non ha prodotto JSON valido; restituisco il testo grezzo. Raw (primi 1500 char):\n{Raw}",
                Truncate(content, 1500));
            return new { ok = false, raw = cleaned, model = _model, elapsedMs = sw.ElapsedMilliseconds };
        }
    }

    /// <summary>
    /// Estrae il primo oggetto JSON bilanciato da un testo qualunque, gestendo
    /// stringhe con escape. Ritorna null se non trova una coppia { ... } valida.
    /// </summary>
    private static string? TryExtractJsonObject(string text)
    {
        int start = text.IndexOf('{');
        if (start < 0) return null;
        int depth = 0; bool inStr = false; bool esc = false;
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (esc) { esc = false; continue; }
            if (c == '\\') { esc = true; continue; }
            if (c == '"') { inStr = !inStr; continue; }
            if (inStr) continue;
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return text[start..(i + 1)];
            }
        }
        return null;
    }

    private async Task<string> ChatAsync(string userPrompt, CancellationToken ct)
    {
        var http = _httpFactory.CreateClient("llm");
        http.Timeout = TimeSpan.FromMinutes(15); // inferenza CPU-only: la pazienza è una virtù

        // Usiamo l'endpoint NATIVO Ollama /api/chat perché quello OpenAI-compat
        // (/v1/chat/completions) ignora `options.num_ctx` e non conosce `think`
        // né il constraint decoding via JSON schema. Su qwen3:4b CPU-only questi
        // parametri sono la differenza tra un JSON pulito e un output inutile.
        //
        //   format = <JSON schema>    → constrained decoding: il modello è OBBLIGATO
        //     a produrre un JSON che valida su questo schema, con ESATTAMENTE questi
        //     campi. Impedisce al modello di rieco'are il bundle di input.
        //   think = false             → sopprime <think>...</think> di qwen3
        //   options.num_ctx = 8192    → forza il modello a 8k context
        //   options.num_predict=1024  → cap sui token generati
        var schema = new
        {
            type = "object",
            properties = new Dictionary<string, object>
            {
                ["root_cause"] = new { type = "string" },
                ["categoria"] = new
                {
                    type = "string",
                    @enum = new[] { "endpoint", "rete", "configurazione",
                                     "capacita", "comportamento_utente", "sconosciuta" }
                },
                ["confidenza"] = new { type = "number", minimum = 0.0, maximum = 1.0 },
                ["timeline"] = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["t"] = new { type = "string" },
                            ["evento"] = new { type = "string" }
                        },
                        required = new[] { "t", "evento" }
                    }
                },
                ["azione_suggerita"] = new { type = "string" },
                ["riferimenti"] = new
                {
                    type = "array",
                    items = new { type = "string" }
                }
            },
            required = new[] { "root_cause", "categoria", "confidenza",
                               "timeline", "azione_suggerita", "riferimenti" }
        };

        var body = JsonSerializer.Serialize(new
        {
            model = _model,
            stream = false,
            think = false,
            format = schema,
            messages = new object[]
            {
                new { role = "system", content = SystemPrompt },
                new { role = "user",   content = userPrompt }
            },
            options = new
            {
                temperature = 0.1,
                num_ctx = 8192,
                num_predict = 1024,
                top_k = 20,
                stop = new[] { "\n\n\n", "</s>" }
            }
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/chat");
        req.Content = new StringContent(body, Encoding.UTF8, "application/json");

        var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var errBody = await resp.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException(
                $"LLM {(int)resp.StatusCode} {resp.StatusCode}: {Truncate(errBody, 500)}");
        }

        // /api/chat non-stream: { "message": { "role": "...", "content": "..." }, "done": true, ... }
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        return doc.RootElement.GetProperty("message").GetProperty("content").GetString() ?? "";
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
