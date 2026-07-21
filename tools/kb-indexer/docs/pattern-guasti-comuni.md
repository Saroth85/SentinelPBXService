# Pattern di guasto comuni in un PBX Asterisk

## Endpoint non registrato
Sintomi: chiamate verso l'interno falliscono subito con causa 20 (Subscriber Absent) o 3 (No Route); lo stato dell'endpoint via ARI/qualify è "offline" o "unknown"; nessun evento di canale per il lato chiamato. Cause tipiche: dispositivo spento, credenziali errate dopo un cambio password, NAT/firewall che blocca il REGISTER, scadenza della registrazione senza rinnovo. Verifiche: pjsip show contacts, log del REGISTER, raggiungibilità IP del terminale.

## Congestione / capacità esaurita
Sintomi: fallimenti con causa 34, SIP 503 dal trunk, picchi correlati all'orario. Cause: limite di canali del trunk raggiunto, dimensionamento insufficiente, loop di richiamata automatica. Verifiche: conteggio canali attivi nel periodo, configurazione limiti trunk, pattern temporale nel CDR.

## Trunk/gateway irraggiungibile
Sintomi: tutte le chiamate verso l'esterno falliscono (causa 38 o timeout), l'endpoint del trunk risulta offline al qualify, il probe OPTIONS va in timeout. Cause: gateway giù, rotta IP persa, firewall. Verifiche: probe SIP OPTIONS verso il gateway, ping/traceroute, stato interfacce.

## Incompatibilità codec
Sintomi: chiamata rifiutata con SIP 488 (Not Acceptable Here) o stabilita ma senza audio in una direzione. Cause: liste allow/disallow disgiunte tra endpoint, transcodifica non disponibile. Verifiche: confronto codec configurati sui due endpoint, "core show translation".

## Registrazioni intermittenti (flapping)
Sintomi: endpoint che alterna online/offline al qualify, chiamate che a volte passano e a volte no. Cause: NAT con binding UDP che scade, rete radio/mobile instabile, qualify_frequency maggiore del timeout NAT. Verifiche: serie storica degli EndpointStateChange, RTT del probe verso il terminale.

## PBX irraggiungibile
Sintomi: il collettore di osservabilità perde il WebSocket ARI, nessun evento in arrivo, probe OPTIONS in timeout verso il PBX stesso. In un sistema mission-critical il monitoraggio deve sopravvivere al guasto del monitorato: riconnessione automatica con backoff e allarme immediato all'operatore.
