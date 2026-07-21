// sentinel-probe — sonda SIP OPTIONS a basso livello (UDP puro, zero dipendenze)
// Misura RTT e packet loss verso un PBX: il "ping" delle reti mission-critical.
//
// Uso: sentinel-probe <host> [porta=5060] [count=10] [intervallo_ms=1000]
// Output: una riga JSON per probe + riepilogo finale.

#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <random>
#include <string>
#include <thread>
#include <vector>

#ifdef _WIN32
  #include <winsock2.h>
  #include <ws2tcpip.h>
  #pragma comment(lib, "ws2_32.lib")
  using socket_t = SOCKET;
  static bool sock_valid(socket_t s) { return s != INVALID_SOCKET; }
  static void sock_close(socket_t s) { closesocket(s); }
#else
  #include <arpa/inet.h>
  #include <netdb.h>
  #include <sys/socket.h>
  #include <unistd.h>
  using socket_t = int;
  static bool sock_valid(socket_t s) { return s >= 0; }
  static void sock_close(socket_t s) { close(s); }
#endif

namespace {

std::string random_token(size_t len) {
    static const char charset[] = "abcdefghijklmnopqrstuvwxyz0123456789";
    static std::mt19937 rng{std::random_device{}()};
    std::uniform_int_distribution<size_t> dist(0, sizeof(charset) - 2);
    std::string out;
    out.reserve(len);
    for (size_t i = 0; i < len; ++i) out.push_back(charset[dist(rng)]);
    return out;
}

std::string build_options(const std::string& host, int port, const std::string& branch,
                          const std::string& tag, const std::string& call_id, int cseq) {
    char buf[1024];
    std::snprintf(buf, sizeof(buf),
        "OPTIONS sip:probe@%s:%d SIP/2.0\r\n"
        "Via: SIP/2.0/UDP 0.0.0.0:5555;branch=z9hG4bK%s;rport\r\n"
        "Max-Forwards: 70\r\n"
        "From: \"SentinelProbe\" <sip:sentinel-probe@invalid>;tag=%s\r\n"
        "To: <sip:probe@%s:%d>\r\n"
        "Call-ID: %s@sentinel-probe\r\n"
        "CSeq: %d OPTIONS\r\n"
        "Contact: <sip:sentinel-probe@0.0.0.0:5555>\r\n"
        "User-Agent: SentinelProbe/1.0\r\n"
        "Accept: application/sdp\r\n"
        "Content-Length: 0\r\n\r\n",
        host.c_str(), port, branch.c_str(), tag.c_str(),
        host.c_str(), port, call_id.c_str(), cseq);
    return std::string(buf);
}

// Estrae "SIP/2.0 200 OK" -> codice 200, ragione "OK"
bool parse_status(const char* resp, int& code, std::string& reason) {
    if (std::strncmp(resp, "SIP/2.0 ", 8) != 0) return false;
    code = std::atoi(resp + 8);
    const char* sp = std::strchr(resp + 8, ' ');
    const char* eol = std::strstr(resp, "\r\n");
    if (sp && eol && eol > sp) reason.assign(sp + 1, eol);
    return code > 0;
}

} // namespace

int main(int argc, char** argv) {
    if (argc < 2) {
        std::fprintf(stderr,
            "Uso: %s <host> [porta=5060] [count=10] [intervallo_ms=1000]\n", argv[0]);
        return 1;
    }
    const std::string host = argv[1];
    const int port = argc > 2 ? std::atoi(argv[2]) : 5060;
    const int count = argc > 3 ? std::atoi(argv[3]) : 10;
    const int interval_ms = argc > 4 ? std::atoi(argv[4]) : 1000;

#ifdef _WIN32
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        std::fprintf(stderr, "WSAStartup fallita\n");
        return 1;
    }
#endif

    // Risoluzione host
    addrinfo hints{};
    hints.ai_family = AF_INET;
    hints.ai_socktype = SOCK_DGRAM;
    addrinfo* res = nullptr;
    if (getaddrinfo(host.c_str(), std::to_string(port).c_str(), &hints, &res) != 0 || !res) {
        std::fprintf(stderr, "{\"error\":\"risoluzione host fallita\",\"host\":\"%s\"}\n", host.c_str());
        return 1;
    }

    socket_t sock = socket(AF_INET, SOCK_DGRAM, 0);
    if (!sock_valid(sock)) {
        std::fprintf(stderr, "{\"error\":\"creazione socket fallita\"}\n");
        freeaddrinfo(res);
        return 1;
    }

    // Timeout di ricezione: 2 secondi
#ifdef _WIN32
    DWORD tv = 2000;
    setsockopt(sock, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&tv), sizeof(tv));
#else
    timeval tv{2, 0};
    setsockopt(sock, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof(tv));
#endif

    int received = 0;
    double rtt_min = 1e9, rtt_max = 0, rtt_sum = 0;

    for (int i = 1; i <= count; ++i) {
        const std::string msg = build_options(host, port,
            random_token(10), random_token(8), random_token(12), i);

        const auto t0 = std::chrono::steady_clock::now();
        sendto(sock, msg.c_str(), static_cast<int>(msg.size()), 0,
               res->ai_addr, static_cast<int>(res->ai_addrlen));

        char reply[2048];
        const int n = static_cast<int>(recvfrom(sock, reply, sizeof(reply) - 1, 0, nullptr, nullptr));
        const auto t1 = std::chrono::steady_clock::now();

        if (n > 0) {
            reply[n] = '\0';
            const double rtt =
                std::chrono::duration<double, std::milli>(t1 - t0).count();
            int code = 0;
            std::string reason;
            parse_status(reply, code, reason);
            std::printf(
                "{\"seq\":%d,\"status\":%d,\"reason\":\"%s\",\"rtt_ms\":%.2f}\n",
                i, code, reason.c_str(), rtt);
            ++received;
            rtt_sum += rtt;
            if (rtt < rtt_min) rtt_min = rtt;
            if (rtt > rtt_max) rtt_max = rtt;
        } else {
            std::printf("{\"seq\":%d,\"status\":0,\"reason\":\"timeout\",\"rtt_ms\":null}\n", i);
        }
        std::fflush(stdout);
        if (i < count) std::this_thread::sleep_for(std::chrono::milliseconds(interval_ms));
    }

    const double loss = 100.0 * (count - received) / count;
    std::printf(
        "{\"summary\":{\"target\":\"%s:%d\",\"sent\":%d,\"received\":%d,"
        "\"loss_pct\":%.1f,\"rtt_min_ms\":%.2f,\"rtt_avg_ms\":%.2f,\"rtt_max_ms\":%.2f}}\n",
        host.c_str(), port, count, received, loss,
        received ? rtt_min : 0.0,
        received ? rtt_sum / received : 0.0,
        received ? rtt_max : 0.0);

    sock_close(sock);
    freeaddrinfo(res);
#ifdef _WIN32
    WSACleanup();
#endif
    return received > 0 ? 0 : 2;
}
