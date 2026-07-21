# Cause di hangup (Q.850) in Asterisk

## Causa 16 — Normal Clearing
Terminazione normale: una delle parti ha riagganciato. Non è un errore. In una RCA, causa 16 con durata molto breve (< 2s) può comunque indicare un problema percepito dall'utente (audio assente, riaggancio immediato).

## Causa 17 — User Busy
Il destinatario è occupato. Corrisponde tipicamente a SIP 486. Frequenza alta e concentrata su un endpoint può indicare un terminale bloccato con una chiamata appesa.

## Causa 18 e 19 — No User Responding / No Answer
Il destinatario non ha risposto: la chiamata è arrivata (18: nessuna risposta di segnalazione; 19: squillo senza risposta entro il timeout del Dial). Da distinguere dal caso in cui l'endpoint non è proprio raggiungibile.

## Causa 20 — Subscriber Absent
Il destinatario non è raggiungibile: tipico di un endpoint SIP senza contatti registrati (registrazione scaduta, dispositivo spento, rete assente). In PJSIP corrisponde spesso a un Dial verso un AOR senza contatti. Verifica: "pjsip show aors" e lo stato qualify dell'endpoint.

## Causa 21 — Call Rejected
Chiamata rifiutata esplicitamente dal destinatario o da una policy (SIP 403/603).

## Causa 3 — No Route To Destination
Nessun instradamento verso la destinazione. In Asterisk compare quando il Dial fallisce perché il canale di destinazione non è creabile: endpoint inesistente o senza contatti, trunk non disponibile.

## Causa 34 — Circuit/Channel Congestion
Nessun canale/circuito disponibile: capacità esaurita sul trunk o congestione simulata (applicazione Congestion nel dialplan). Corrisponde tipicamente a SIP 503. Pattern ricorrente negli orari di punta = dimensionamento insufficiente.

## Causa 38 — Network Out Of Order
La rete di trasporto non funziona: il peer non risponde a livello di segnalazione. Tipico quando il gateway o il trunk remoto è irraggiungibile a livello IP.
