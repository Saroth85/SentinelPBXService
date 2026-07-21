# Codici di risposta SIP

## 1xx — Provisionali
Risposte informative durante la costruzione della chiamata. 100 Trying indica che il server ha ricevuto la richiesta; 180 Ringing che l'utente remoto sta squillando; 183 Session Progress trasporta early media. Una chiamata che si ferma a 100 Trying senza mai vedere 180/183 suggerisce che l'INVITE si è perso a valle o che il dialplan non instrada.

## 4xx — Errori lato client/richiesta
Il server ha ricevuto la richiesta ma non può soddisfarla. I più frequenti: 401/407 richiedono autenticazione (normale come primo scambio, patologico se si ripete in loop: credenziali errate); 403 Forbidden indica rifiuto di policy o ACL; 404 Not Found significa che l'interno o l'URI non esiste nel dialplan; 408 Request Timeout che il destinatario non ha risposto in tempo; 480 Temporarily Unavailable che l'utente è noto ma non raggiungibile ora (spesso: endpoint non registrato); 486 Busy Here che il destinatario è occupato; 488 Not Acceptable Here segnala incompatibilità di media/codec tra le parti.

## 5xx — Errori lato server
Il server non può processare una richiesta valida. 500 Server Internal Error è un guasto generico; 503 Service Unavailable indica sovraccarico o servizio in manutenzione (in un trunk: capacità esaurita o gateway giù); 504 Server Time-out che un server a monte non ha risposto.

## 6xx — Fallimenti globali
Nessun server può soddisfare la richiesta. 600 Busy Everywhere e 603 Decline indicano un rifiuto esplicito dell'utente su tutti i suoi terminali.
