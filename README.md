# SentinelPBX

Laboratorio di **osservabilità e diagnosi AI-assistita per reti di comunicazione mission-critical**.

Un PBX Asterisk containerizzato, un servizio .NET 8 che lo osserva in tempo reale via ARI,
una dashboard da control room, una sonda C++ per misure di rete a basso livello,
e un agente di Root Cause Analysis che gira **interamente in locale** (Ollama):
nessun dato lascia il perimetro.

**Principio di design:** in un contesto mission-critical l'AI accelera la comprensione,
la decisione resta all'operatore. L'agente è advisory e read-only: la raccolta dei dati
è deterministica (codice), l'AI interpreta e spiega.

## Architettura

```
 Softphone / SIPp                        Dashboard (browser)
        │                                       ▲ SignalR
        ▼ SIP/RTP                               │
 ┌──────────────┐   ARI (WS+REST)   ┌───────────┴────────────┐
 │   Asterisk    │◄─────────────────►│  SentinelPbx.Service   │
 │   (Docker)    │                   │  .NET 8                │
 └──────┬───────┘                   │  · AriListener (resiliente)
        │ CDR/log                    │  · IncidentCollector (deterministico)
        ▼                            │  · RcaAgent ──► Ollama (Docker)
 data/asterisk-logs                  │  · KnowledgeBase (RAG, kb.json)
                                     └────────────────────────┘
 tools/sip-probe (C++)  ──OPTIONS──► Asterisk     tools/kb-indexer (Python) ──► kb.json
```

| Componente | Linguaggio | Ruolo |
|---|---|---|
| `src/SentinelPbx.Service` | C# / .NET 8 | Listener ARI resiliente, stato, dashboard SignalR, agente RCA |
| `tools/sip-probe` | C++ | Sonda SIP OPTIONS: RTT e packet loss verso il PBX |
| `tools/kb-indexer` | Python | Indicizza la KB (codici SIP, cause hangup) in embeddings |
| `asterisk/`, `sipp/` | conf/Docker | PBX, scenari di guasto, generatore di traffico |

## Prerequisiti

- Docker Desktop
- .NET 8 SDK
- Python 3.10+
- (opzionale, per la sonda) CMake + un compilatore C++ (MSVC/MinGW su Windows, g++ su Linux)
- VS Code: apri la cartella, accetta le estensioni consigliate

## Setup — passo per passo

Tutti i comandi dalla radice del repo. In VS Code: `Terminal → Run Task` per i task numerati.

**1. Infrastruttura**
```bash
docker compose up -d
```

**2. Modelli (una tantum, restano nel volume)**
```bash
docker exec sentinel-ollama ollama pull qwen3:8b
docker exec sentinel-ollama ollama pull nomic-embed-text
```

**3. Knowledge base**
```bash
python tools/kb-indexer/build_kb.py
```
Produce `tools/kb-indexer/kb.json` con gli embeddings delle voci (codici SIP, cause Q.850, pattern di guasto).

**4. Servizio .NET**
```bash
dotnet run --project src/SentinelPbx.Service
```
Dashboard su **http://localhost:5080** — il badge deve dire `PBX ONLINE`.

**5. Softphone (facoltativo ma consigliato)**
Registra MicroSIP/Zoiper/Linphone su `localhost:5060`:

| Interno | Password | Note |
|---|---|---|
| 6001 | demo6001 | Operatore Uno |
| 6002 | demo6002 | Operatore Due |
| 6003 | demo6003 | **Non registrarlo mai**: è lo scenario di guasto |

Prova: chiama `9999` (echo test), poi `6002` da `6001`. Le chiamate compaiono live in dashboard.

**6. Traffico simulato (SIPp)**
```bash
# 20 chiamate che vanno a buon fine, 2 al secondo
docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s service -m 20 -r 2
```

**7. Sonda C++ (opzionale)**
```bash
cd tools/sip-probe
cmake -B build && cmake --build build
./build/sentinel-probe localhost 5060 10 500
```
Output: una riga JSON per probe (status, RTT) + riepilogo con loss e min/avg/max.

## Provocare guasti (e farli spiegare all'AI)

**Endpoint non raggiungibile** — chiama `6003` da un softphone (o `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s 6003 -m 5 -r 1`). La chiamata fallisce; in dashboard la riga dello storico è rossa → **Analizza**: l'agente raccoglie bundle deterministico, cerca in KB e spiega (endpoint senza contatti registrati, causa Q.850, azione suggerita).

**Congestione** — chiama `6666`: il dialplan risponde con Congestion (causa 34) → Analizza.

**PBX giù (fault tolerance)** — con la dashboard aperta:
```bash
docker stop sentinel-asterisk
```
Il badge passa a `PBX UNREACHABLE` (lampeggia), il servizio **non muore**: ritenta con backoff.
```bash
docker start sentinel-asterisk
```
Riconnessione automatica, stato ricostruito. Il monitoraggio sopravvive al monitorato.

## Configurazione

`src/SentinelPbx.Service/appsettings.json`:
- `Llm` — provider OpenAI-compatible. Default Ollama locale; per Azure OpenAI o altro cambia `BaseUrl`/`Model`/`ApiKey` (nessuna modifica al codice).
- `Ari`, `Kb`, `Cdr` — endpoint ARI, path KB, path CDR.

## Note di sicurezza

Laboratorio didattico: credenziali banali, nessun TLS/SRTP, ARI esposto in chiaro.
Non usare così com'è fuori da una rete di sviluppo.

## Roadmap

- [x] Asterisk + Ollama containerizzati
- [x] Servizio .NET con ARI resiliente (reconnect + backoff)
- [x] Dashboard control room real-time (SignalR)
- [x] Scenari di guasto + traffico SIPp
- [x] Agente RCA (raccolta deterministica → analisi LLM) con citazioni RAG
- [x] Sonda C++ SIP OPTIONS (RTT / packet loss)
- [ ] Metriche aggregate (ASR, MTTR con/senza agente)
- [ ] Monitoraggio proattivo (agente periodico su qualità e capacità)
- [ ] Valutazione sistematica dell'agente (golden set di incidenti)
