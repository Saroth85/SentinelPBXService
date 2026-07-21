# SentinelPBX — Wiki del progetto

> Manuale operativo completo: architettura, avvio, simulazioni, RCA, troubleshooting.
> Per un'introduzione breve vedi il [README](README.md).

## Indice

1. [Panoramica](#1-panoramica)
2. [Architettura](#2-architettura)
3. [Prerequisiti](#3-prerequisiti)
4. [Setup iniziale (una tantum)](#4-setup-iniziale-una-tantum)
5. [Avvio quotidiano](#5-avvio-quotidiano)
6. [Struttura del repo](#6-struttura-del-repo)
7. [Dashboard di controllo](#7-dashboard-di-controllo)
8. [Simulazione del traffico (SIPp)](#8-simulazione-del-traffico-sipp)
9. [Softphone (chiamate reali)](#9-softphone-chiamate-reali)
10. [Sonda C++ SIP OPTIONS](#10-sonda-c-sip-options)
11. [Agente RCA (Root Cause Analysis)](#11-agente-rca-root-cause-analysis)
12. [Knowledge Base (RAG)](#12-knowledge-base-rag)
13. [Fault tolerance](#13-fault-tolerance)
14. [Configurazione](#14-configurazione)
15. [Troubleshooting](#15-troubleshooting)
16. [Sviluppo](#16-sviluppo)
17. [Sicurezza](#17-sicurezza)

---

## 1. Panoramica

**SentinelPBX** è un laboratorio di **osservabilità e diagnosi AI-assistita** per reti di
comunicazione mission-critical. Include:

- Un **PBX Asterisk** containerizzato (dialplan configurabile con scenari di guasto).
- Un **servizio .NET 8** che osserva il PBX via ARI (WebSocket + REST), mantiene lo stato
  e serve una **dashboard SignalR** in tempo reale.
- Un **agente RCA** locale (Ollama + qwen3:4b) che analizza le chiamate fallite e produce
  un report JSON strutturato (causa, categoria, timeline, azione suggerita).
- Una **Knowledge Base RAG** con codici SIP, cause Q.850 e pattern di guasto Asterisk.
- Un **generatore di traffico SIPp** con estensioni per ogni tipo di fallimento.
- Una **sonda C++** SIP OPTIONS per misure RTT / packet loss.

**Principio di design**: l'AI accelera la comprensione, la decisione resta all'operatore.
L'agente è advisory e read-only. La raccolta dei dati è **deterministica** (C#), l'AI
interpreta e spiega. Nessun dato lascia il perimetro locale.

## 2. Architettura

```
 Softphone / SIPp                        Dashboard (browser)
        │                                       ▲ SignalR /hub/events
        ▼ SIP/RTP                               │
 ┌──────────────┐   ARI (WS+REST)    ┌──────────┴───────────────┐
 │   Asterisk   │◄──────────────────►│ SentinelPbx.Service      │
 │  (Docker)    │                    │ .NET 8, Kestrel :5080    │
 └──────┬───────┘                    │ ├─ AriListener (resil.)  │
        │ CDR/log                    │ ├─ IncidentCollector     │
        ▼                            │ ├─ RcaJobRunner (async)  │
 data/asterisk-logs                  │ └─ RcaAgent ──► Ollama   │
                                     │    └─ KnowledgeBase(RAG) │
                                     └──────────────────────────┘
 tools/sip-probe (C++) ──OPTIONS──► Asterisk
 tools/kb-indexer (Py) ──► kb.json (embeddings nomic-embed-text)
```

| Componente | Linguaggio | Ruolo |
|---|---|---|
| `src/SentinelPbx.Service` | C# / .NET 8 | Listener ARI, stato, dashboard SignalR, agente RCA async |
| `tools/sip-probe` | C++ | Sonda SIP OPTIONS: RTT e packet loss |
| `tools/kb-indexer` | Python | Costruisce `kb.json` con embeddings |
| `asterisk/` | conf files | pjsip, extensions, ari, cdr, logger |
| `sipp/` | Docker | Container SIPp per generare traffico |

**Porte esposte sul host:**

| Servizio | Porta host | Protocollo | Uso |
|---|---|---|---|
| Asterisk SIP | 5060/udp | SIP | Softphone / SIPp |
| Asterisk RTP | 10000-10100/udp | RTP | Audio |
| Asterisk ARI | 8088/tcp | HTTP+WS | Controllo (usato solo dal servizio) |
| Ollama | 11434/tcp | HTTP | Inferenza LLM + embeddings |
| SentinelPbx.Service | 5080/tcp | HTTP+WS | Dashboard + API |

## 3. Prerequisiti

- **Docker Desktop** (con motore attivo)
- **.NET 8 SDK**
- **Python 3.10+** con `pip`
- **PowerShell** (i comandi sono per Windows; su Linux/macOS sostituisci `;` con `&&`)
- (opzionale) **CMake + compilatore C++** per la sonda
- **VS Code** (facoltativo): i task numerati sono definiti in `.vscode/tasks.json`

**Risorse consigliate**: 8 GB RAM libera, 4 core CPU. Il modello qwen3:4b su CPU decode a
~3 tok/s: un'analisi RCA richiede ~2-3 minuti.

## 4. Setup iniziale (una tantum)

### 4.1 Avvia infrastruttura Docker

```powershell
docker compose up -d
```

Servizi che partono: `sentinel-asterisk`, `sentinel-ollama`. Il container `sipp` è profilato
`traffic` e parte solo su richiesta.

### 4.2 Scarica i modelli LLM (~3 GB)

```powershell
docker exec sentinel-ollama ollama pull qwen3:4b
docker exec sentinel-ollama ollama pull nomic-embed-text
```

I modelli restano nel volume `ollama-models`, sopravvivono ai restart.

### 4.3 Costruisci la Knowledge Base

```powershell
python tools/kb-indexer/build_kb.py
```

Legge `tools/kb-indexer/docs/*.md`, chiama Ollama per gli embeddings e scrive
`tools/kb-indexer/kb.json` (~18 voci).

### 4.4 Compila il servizio .NET

```powershell
dotnet build src\SentinelPbx.Service\SentinelPbx.Service.csproj
```

## 5. Avvio quotidiano

### 5.1 Verifica infrastruttura

```powershell
docker compose ps
```

Se `sentinel-asterisk` o `sentinel-ollama` sono giù:

```powershell
docker compose up -d
```

### 5.2 Avvia il servizio .NET

```powershell
dotnet run --project src\SentinelPbx.Service
```

Attendi le righe:
```
info: SentinelPbx.Service.Ari.AriListener[0] Connesso al WebSocket ARI
info: Microsoft.Hosting.Lifetime[14]         Now listening on: http://localhost:5080
```

### 5.3 Apri la dashboard

Vai a **http://localhost:5080** — il badge in alto deve dire **PBX ONLINE**.

### 5.4 Stop pulito

- Servizio .NET: `Ctrl+C` nel terminale
- Infrastruttura: `docker compose down` (aggiungi `-v` per cancellare anche i volumi)

## 6. Struttura del repo

```
sentinelpbx/
├── docker-compose.yml         # orchestrazione asterisk + ollama + sipp
├── README.md                  # introduzione breve
├── WIKI.md                    # questo file
├── SentinelPbx.sln            # solution .NET
│
├── asterisk/                  # configurazione PBX
│   ├── pjsip.conf             # transport, endpoint 6001/6002/6003, trunk sipp
│   ├── extensions.conf        # dialplan: [internal] + [from-sipp] con scenari
│   ├── ari.conf               # user "sentinel" / password "sentinel-demo"
│   ├── http.conf              # HTTP server per ARI (:8088)
│   ├── cdr.conf, cdr_csv.conf # logging CDR su CSV
│   ├── logger.conf            # verbose + full log
│   └── rtp.conf               # range 10000-10100
│
├── data/asterisk-logs/        # log Asterisk (mount volume)
│
├── sipp/
│   └── Dockerfile             # container SIPp
│
├── src/SentinelPbx.Service/
│   ├── Program.cs             # DI, minimal API, Kestrel timeouts, SignalR
│   ├── appsettings.json       # config Ari/Llm/Kb/Cdr
│   ├── Ari/AriListener.cs     # WebSocket ARI resiliente
│   ├── State/PbxState.cs      # snapshot in-memory delle chiamate/endpoint/eventi
│   ├── Hubs/EventsHub.cs      # SignalR hub /hub/events
│   ├── Rca/
│   │   ├── IncidentCollector.cs  # raccolta deterministica del bundle
│   │   ├── KnowledgeBase.cs      # RAG con embeddings coseno
│   │   ├── RcaAgent.cs           # prompt + chiamata Ollama con JSON schema
│   │   └── RcaJobRunner.cs       # esecuzione async + broadcast SignalR
│   └── wwwroot/index.html     # dashboard (vanilla JS + SignalR client)
│
└── tools/
    ├── kb-indexer/
    │   ├── build_kb.py        # indicizza docs/*.md → kb.json
    │   └── docs/              # markdown della KB
    └── sip-probe/
        ├── main.cpp           # sonda SIP OPTIONS
        └── CMakeLists.txt
```

## 7. Dashboard di controllo

**URL**: http://localhost:5080

**Sezioni**:
- **Header**: stato PBX (`ONLINE`/`UNREACHABLE`) — lampeggia in caso di disconnessione ARI
- **Endpoint**: lista pjsip con stato (`Registered`/`Unavailable`/`Unknown`) e dot colorato
- **Chiamate attive**: chiamate in corso (verde) — si aggiornano live
- **Storico**: chiamate concluse — rosse se `Cause ≠ 16`, con bottone **Analizza**
- **Log eventi**: coda scorrevole degli eventi ARI ricevuti (ChannelCreated, Hangup, ...)

**Comportamento del bottone Analizza**:
1. Click → `POST /api/rca/{channelId}` → **risposta immediata 202** con `jobId`
2. Bottone si disabilita, appare uno spinner con contatore secondi
3. In background il servizio raccoglie il bundle, cerca in KB, chiama l'LLM
4. Quando pronto: evento SignalR `rcaResult` → la card mostra causa/categoria/timeline/azione
5. Se qualcosa fallisce (LLM giù, JSON invalido): messaggio d'errore nella stessa card

**Aggiornamento automatico**: SignalR event `update` invia un snapshot completo dello stato
ogni volta che cambia qualcosa (chiamata nuova, endpoint su/giù, evento ARI).

## 8. Simulazione del traffico (SIPp)

Il container SIPp usa lo scenario built-in `uac` (User Agent Client). Sintassi:

```
docker compose run --rm sipp -sn uac <asterisk-ip>:<port> -s <extension> -m <total> -r <cps> [-d <ms>]
```

- `-sn uac` — scenario UAC built-in
- `-s <extension>` — Request-URI (numero chiamato)
- `-m <N>` — numero totale chiamate
- `-r <N>` — chiamate al secondo (call rate)
- `-d <ms>` — durata di ogni chiamata in ms (client-side pause prima del BYE)

**IP di Asterisk**: `172.28.0.10` (rete docker `sentinel`, subnet `172.28.0.0/24`).

### 8.1 Chiamate positive

**Chiamata standard** (Answer 1s Hangup → Cause=16 Normal Clearing):
```powershell
docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s service -m 5 -r 1
```

**Burst di 20 chiamate a 2/s**:
```powershell
docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s service -m 20 -r 2
```

**Chiamata di durata variabile** con `-d`:
```powershell
# 5 secondi
docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s service -m 3 -r 1 -d 5000
# 30 secondi
docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s service -m 3 -r 1 -d 30000
# 2 minuti (visibile come chiamata attiva a lungo)
docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s service -m 2 -r 1 -d 120000
```

### 8.2 Chiamate in errore — catalogo per causa

Ogni scenario è un'estensione dedicata in `asterisk/extensions.conf` sezione `[from-sipp]`:

| Estensione | Cause Q.850 | Descrizione | Comando |
|---|---|---|---|
| `6003` | 3 | No route to destination (endpoint mai registrato) | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s 6003 -m 2 -r 1` |
| `busy` | 17 | User busy | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s busy -m 2 -r 1` |
| `noanswer` | 19 | No answer (Progress + Wait 8s) | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s noanswer -m 2 -r 1` |
| `rejected` | 21 | Call rejected | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s rejected -m 2 -r 1` |
| `outoforder` | 27 | Destination out of order | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s outoforder -m 2 -r 1` |
| `nocircuit` | 34 | No circuit/channel available (saturazione trunk) | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s nocircuit -m 2 -r 1` |
| `netdown` | 38 | Network out of order | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s netdown -m 2 -r 1` |
| `tempfail` | 41 | Temporary failure | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s tempfail -m 2 -r 1` |
| `6666` | 42 | Switching equipment congestion | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s 6666 -m 2 -r 1` |
| `nochannel` | 44 | Requested channel not available | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s nochannel -m 2 -r 1` |
| `noresource` | 47 | Resource unavailable | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s noresource -m 2 -r 1` |
| *qualsiasi estensione non definita* | — | SIP 404 Not Found | `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s inesistente99 -m 2 -r 1` |

### 8.3 Sequenze utili

**Un fallimento per ogni causa** (~20 s):
```powershell
'6003','busy','rejected','outoforder','nocircuit','netdown','tempfail','nochannel','noresource','6666','noanswer' | ForEach-Object {
  docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s $_ -m 1 -r 1
}
```

**Stress: 50 chiamate al 50% failure rate** (misto):
```powershell
1..25 | ForEach-Object {
  docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s service -m 1 -r 1
  docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s 6003 -m 1 -r 1
}
```

**Alto tasso di guasti** (5 chiamate a 2/s verso endpoint morto):
```powershell
docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s 6003 -m 5 -r 2
```

### 8.4 Ricaricare il dialplan dopo modifiche

Dopo aver modificato `asterisk/extensions.conf`:

```powershell
docker exec sentinel-asterisk asterisk -rx "dialplan reload"
```

Non serve restart del container.

## 9. Softphone (chiamate reali)

Registra un softphone (MicroSIP, Zoiper, Linphone, Blink) su `localhost:5060`:

| Interno | Password | Note |
|---|---|---|
| 6001 | demo6001 | Operatore Uno |
| 6002 | demo6002 | Operatore Due |
| 6003 | demo6003 | **Non registrarlo mai**: usato come endpoint guasto |

**Chiamate di prova** dalla sezione `[internal]` del dialplan:

| Composizione | Effetto |
|---|---|
| `9999` | Echo test (Answer + Playback + Echo) |
| `6001`, `6002` | Chiama l'altro interno (Dial 20s) |
| `6003` | Fallisce (endpoint non registrato) — **candidato per RCA** |
| `6666` | Congestion (fallimento immediato) |

## 10. Sonda C++ SIP OPTIONS

Misura RTT e packet loss inviando SIP OPTIONS periodici al PBX.

**Build** (Windows con MSVC o MinGW, Linux con g++):
```powershell
cd tools\sip-probe
cmake -B build
cmake --build build --config Release
```

**Esecuzione**:
```powershell
.\build\Release\sentinel-probe.exe localhost 5060 10 500
# args: <host> <port> <numero_probe> <intervallo_ms>
```

Output: una riga JSON per probe (con `status`, `rtt_ms`) più un riepilogo finale con
loss %, min/avg/max RTT.

## 11. Agente RCA (Root Cause Analysis)

### 11.1 Come funziona

1. **Utente clicca Analizza** su una chiamata rossa in dashboard
2. **`POST /api/rca/{channelId}`** — il servizio risponde **subito 202** con `jobId`,
   l'analisi parte in background (`RcaJobRunner`).
3. **`IncidentCollector.Collect(channelId)`** costruisce un bundle **deterministico**:
   - Metadati chiamata (id, name, caller, start/end, cause + causeTxt)
   - Eventi ARI del canale (ChannelCreated, Dialplan, Varset, Hangup, Destroyed)
   - Contesto: ultimi 8 eventi ARI globali (rumore ambiente)
   - Snapshot endpoint attuale
   - Righe CDR corrispondenti (se presenti)
4. **`KnowledgeBase.SearchAsync(query, topK=3)`** recupera i 3 estratti più simili
   (embedding coseno con `nomic-embed-text`).
5. **`RcaAgent.AnalyzeAsync`** costruisce il prompt e chiama Ollama `/api/chat` (nativo)
   con:
   - `format: <JSON schema strict>` — Ollama **obbliga** il modello a produrre esattamente
     `{root_cause, categoria, confidenza, timeline, azione_suggerita, riferimenti}`
   - `think: false` — sopprime `<think>...</think>` di qwen3
   - `options.num_ctx: 8192`, `num_predict: 1024`, `temperature: 0.1`, `top_k: 20`
6. **Broadcast SignalR** `rcaResult` con il report → la dashboard rende la card.

### 11.2 Schema del report

```json
{
  "root_cause": "spiegazione sintetica della causa principale",
  "categoria": "endpoint | rete | configurazione | capacita | comportamento_utente | sconosciuta",
  "confidenza": 0.0,
  "timeline": [ { "t": "istante o offset", "evento": "cosa è successo" } ],
  "azione_suggerita": "cosa dovrebbe verificare/fare l'operatore",
  "riferimenti": [ "titolo voce KB usata, se pertinente" ]
}
```

### 11.3 Endpoint API

| Metodo | Path | Descrizione |
|---|---|---|
| `GET`  | `/api/state` | Snapshot completo dello stato PBX |
| `POST` | `/api/rca/{channelId}` | Avvia job RCA async → `202 { jobId, status: "running" }` |
| `GET`  | `/api/rca/status/{jobId}` | Polling opzionale: `{ status, result }` |
| `WS`   | `/hub/events` | SignalR hub (eventi `update`, `rcaResult`) |

### 11.4 Perché tutti questi accorgimenti

Sviluppo iterativo. In sintesi:

- **Async job pattern**: qwen3:4b su CPU impiega 2-3 min → una richiesta HTTP sincrona farebbe
  scadere il fetch del browser (`Failed to fetch`). Con 202 + SignalR il browser non aspetta.
- **Endpoint nativo `/api/chat`** invece di `/v1/chat/completions`: quest'ultimo su Ollama
  **ignora** `options.num_ctx` e non conosce `think` né i JSON schema strict.
- **JSON schema strict** invece di `format: "json"`: quest'ultimo lasciava a qwen3:4b la libertà
  di rieco'are il bundle di input (produceva `{"Call":{...},"CallEvents":[...]}`) invece del
  report. Con lo schema Ollama impone che il primo campo sia `root_cause`, il secondo
  `categoria` con `enum` chiuso, ecc.
- **`OLLAMA_CONTEXT_LENGTH=8192`** (env docker-compose): forza il modello a caricarsi con 8k
  invece dei 4k default → il prompt (~2000 token) + risposta stanno larghi.
- **Truncate bundle a 3000 char**: su un modello 4b un payload più grande satura il contesto
  utile per la risposta.
- **`ContextEvents.Take(8)`** (invece di 40): meno rumore, il modello si concentra sui fatti.

## 12. Knowledge Base (RAG)

**Sorgente**: `tools/kb-indexer/docs/*.md`
- `codici-risposta-sip.md` — 1xx/2xx/3xx/4xx/5xx/6xx con significato
- `cause-hangup-asterisk.md` — codici Q.850 mappati a scenari
- `pattern-guasti-comuni.md` — checklist diagnostiche

**Build**: `python tools/kb-indexer/build_kb.py` → `kb.json` con embeddings.

**Formato `kb.json`**:
```json
[
  { "id": "...", "title": "...", "text": "...", "embedding": [0.12, ...] }
]
```

**Ricerca** (`KnowledgeBase.SearchAsync`): embedding della query via Ollama →
similarità coseno vs ogni voce → top-K.

Per aggiungere voci: crea un `.md` in `docs/`, rilancia lo script, riavvia il servizio
(che ricarica `kb.json` alla prima analisi).

## 13. Fault tolerance

**PBX down mentre il servizio è vivo**:
```powershell
docker stop sentinel-asterisk
```
- Badge dashboard passa a `PBX UNREACHABLE` (lampeggia)
- Il servizio .NET **non** crasha: `AriListener` ritenta con backoff esponenziale
- Log servizio mostra `WebSocket disconnesso, riconnessione tra Xs`

**Ripristino**:
```powershell
docker start sentinel-asterisk
```
- Riconnessione automatica al WebSocket ARI
- Rebuild stato: `/ari/endpoints` + `/ari/channels`
- Badge torna verde

**Ollama down**: le analisi RCA falliscono con `LLM non raggiungibile o errore inferenza`
nell'output della card. Il resto della dashboard funziona regolarmente.

## 14. Configurazione

`src/SentinelPbx.Service/appsettings.json`:

```json
{
  "Ari": {
    "BaseUrl": "http://localhost:8088",
    "User": "sentinel",
    "Password": "sentinel-demo",
    "App": "sentinel"
  },
  "Llm": {
    "BaseUrl": "http://localhost:11434",
    "Model": "qwen3:4b",
    "ApiKey": "ollama"
  },
  "Kb": {
    "Path": "tools/kb-indexer/kb.json",
    "OllamaBaseUrl": "http://localhost:11434",
    "EmbeddingModel": "nomic-embed-text"
  },
  "Cdr": { "Path": "data/asterisk-logs/cdr-csv/Master.csv" }
}
```

**Cambiare provider LLM** (es. Azure OpenAI): modifica `Llm.BaseUrl` e `Llm.Model`,
metti la key in `Llm.ApiKey`. Il codice usa un client HTTP standard, nessuna dipendenza
proprietaria. Nota: con endpoint non-Ollama probabilmente devi tornare a
`/v1/chat/completions` (adatta `RcaAgent.ChatAsync`).

**Cambiare modello** (esempio qwen3:8b più capace ma più lento):
```powershell
docker exec sentinel-ollama ollama pull qwen3:8b
# poi modifica appsettings.json → "Model": "qwen3:8b"
```

**Context window Ollama**: in `docker-compose.yml` env `OLLAMA_CONTEXT_LENGTH=8192`.
Aumentarlo consuma più RAM (KV cache).

## 15. Troubleshooting

### La dashboard mostra "PBX UNREACHABLE"

1. `docker compose ps` — `sentinel-asterisk` è `running`?
2. `docker exec sentinel-asterisk asterisk -rx "pjsip show endpoints"` — Asterisk risponde?
3. Log ARI: `curl -u sentinel:sentinel-demo http://localhost:8088/ari/endpoints` → deve
   restituire JSON, non un 401 o connection refused.
4. Se ARI risponde ma il servizio non si riconnette, riavvia il servizio.

### L'analizza gira per sempre / non arriva risultato

1. Guarda i log del servizio .NET: c'è un errore in `RcaAgent`?
2. `docker logs --tail 20 sentinel-ollama` — Ollama sta processando?
3. `Invoke-WebRequest http://localhost:5080/api/rca/status/<jobId>` — status del job
4. In DevTools browser (F12) → Network → controlla che il WebSocket `/hub/events`
   sia connesso (badge status verde nella sezione WS)

### L'analisi restituisce "output non strutturato"

Con lo schema strict attuale non dovrebbe più capitare. Se accade:
1. Guarda il log del servizio: c'è un `Raw (primi 1500 char):` — controlla cosa ha prodotto
2. Verifica che `format` nello schema JSON sia serializzato correttamente in `RcaAgent.ChatAsync`
3. Prova con `qwen3:8b` se il 4b non tiene lo schema

### Chiamate SIPp non appaiono in dashboard

1. Verifica che SIPp raggiunga Asterisk: `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s service -m 1 -r 1` — l'output SIPp deve dire `1 successful call`.
2. Il servizio .NET deve avere `subscribeAll=true` sul WebSocket ARI (default nel codice).
3. Guarda `docker logs sentinel-asterisk` per vedere l'INVITE in ingresso.

### `dotnet run` non parte per DLL bloccato

Windows tiene lock sul DLL se il servizio non si è chiuso pulito:
```powershell
$dll = 'src\SentinelPbx.Service\bin\Debug\net8.0\SentinelPbx.Service.dll'
if (Test-Path $dll) { Move-Item $dll "$dll.locked" -Force }
dotnet build src\SentinelPbx.Service\SentinelPbx.Service.csproj
Remove-Item src\SentinelPbx.Service\bin\Debug\net8.0\*.locked -Force -ErrorAction SilentlyContinue
```

### Ollama molto lento

- Verifica di aver caricato il modello **piccolo** (`qwen3:4b`, non `qwen3:8b` o `70b`).
- Chiudi altre app che consumano CPU/RAM.
- Su hardware NVIDIA: decommenta la sezione `deploy.resources` in `docker-compose.yml` per
  abilitare la GPU (richiede NVIDIA Container Toolkit).
- Prima chiamata sempre più lenta perché il modello viene caricato in RAM.

## 16. Sviluppo

### Compilazione

```powershell
dotnet build src\SentinelPbx.Service\SentinelPbx.Service.csproj -nologo -v:q
```

### Watch mode (hot reload)

```powershell
dotnet watch --project src\SentinelPbx.Service run
```

### Aggiungere un nuovo scenario di guasto

1. Modifica `asterisk/extensions.conf` sezione `[from-sipp]`, aggiungi:
   ```
   exten => mionome,1,Hangup(<causa-Q850>)
   ```
2. `docker exec sentinel-asterisk asterisk -rx "dialplan reload"`
3. Simula: `docker compose run --rm sipp -sn uac 172.28.0.10:5060 -s mionome -m 1 -r 1`

### Aggiungere un articolo alla KB

1. Crea `tools/kb-indexer/docs/mio-articolo.md` con titolo `#` e corpo
2. `python tools/kb-indexer/build_kb.py`
3. Riavvia il servizio (rilegge `kb.json` alla prima analisi)

### Endpoint API di debug

```powershell
# Stato completo
Invoke-RestMethod http://localhost:5080/api/state | ConvertTo-Json -Depth 5

# Poll di un job
Invoke-RestMethod http://localhost:5080/api/rca/status/<jobId>
```

## 17. Sicurezza

**Laboratorio didattico**, non produzione:

- Credenziali ARI banali (`sentinel-demo`)
- Password endpoint pjsip in chiaro
- Nessun TLS/SRTP
- ARI esposto in HTTP semplice sul host
- Dashboard senza autenticazione

**Prima di usarlo fuori da una rete locale trusted**:
- Metti Asterisk e Ollama su rete Docker isolata, esponi solo `5080` con reverse proxy TLS
- Cambia tutte le password (pjsip, ari)
- Aggiungi autenticazione alla dashboard (es. cookie o header check nel middleware)
- Abilita TLS/SRTP su Asterisk
- Firewall: chiudi 5060/udp e 8088/tcp all'esterno
