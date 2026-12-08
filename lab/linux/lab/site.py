# Сайт стенда: HTTP 203.0.113.10:80, HTTPS :443 и UDP :9999 отвечают адресом посетителя; /generate_204 отвечает 204
# (по нему служба проверяет серверы). DNS на 203.0.113.53 и 1.1.1.1: на любой запрос типа A отвечает 203.0.113.10.
import http.server, socket, socketserver, ssl, threading, time

class Site(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    def do_GET(self):
        if self.path.startswith("/generate_204"):
            self.send_response(204); self.send_header("Content-Length", "0"); self.end_headers(); return
        if self.path.startswith("/big"):  # долгое скачивание: 100 МБ примерно за минуту
            self.send_response(200); self.send_header("Content-Length", str(100 << 20)); self.end_headers()
            chunk = b"x" * (1 << 20)
            try:
                for _ in range(100):
                    self.wfile.write(chunk); time.sleep(0.6)
            except OSError:
                pass
            return
        body = (self.client_address[0] + "\n").encode()
        self.send_response(200); self.send_header("Content-Length", str(len(body))); self.end_headers()
        self.wfile.write(body)
    do_HEAD = do_GET
    def log_message(self, *a): pass

def udp_echo():
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.bind(("203.0.113.10", 9999))
    while True:
        _, addr = s.recvfrom(2048); s.sendto((addr[0] + "\n").encode(), addr)

def dns(ip):
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.bind((ip, 53))
    while True:
        q, addr = s.recvfrom(2048)
        if len(q) < 12: continue
        end = 12
        while end < len(q) and q[end]: end += q[end] + 1
        question = q[12:end + 5]
        qtype = q[end + 1:end + 3]
        if qtype == b"\x00\x01":
            ans = b"\xc0\x0c\x00\x01\x00\x01\x00\x00\x00\x3c\x00\x04" + socket.inet_aton("203.0.113.10")
            s.sendto(q[:2] + b"\x81\x80\x00\x01\x00\x01\x00\x00\x00\x00" + question + ans, addr)
        else:
            s.sendto(q[:2] + b"\x81\x80\x00\x01\x00\x00\x00\x00\x00\x00" + question, addr)

def https(ip):
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.minimum_version = ssl.TLSVersion.TLSv1_3
    ctx.set_alpn_protocols(["http/1.1"])  # сайт умеет только HTTP/1.1
    ctx.load_cert_chain("/opt/lab/site.crt", "/opt/lab/site.key")
    srv = http.server.ThreadingHTTPServer((ip, 443), Site)
    srv.socket = ctx.wrap_socket(srv.socket, server_side=True)
    srv.serve_forever()

threading.Thread(target=udp_echo, daemon=True).start()
for ip in ("203.0.113.53", "1.1.1.1"):
    threading.Thread(target=dns, args=(ip,), daemon=True).start()
# 1.1.1.1:443: сюда служба делает пробное соединение после запуска sing-box, как к настоящему 1.1.1.1.
for ip in ("203.0.113.10", "1.1.1.1"):
    threading.Thread(target=https, args=(ip,), daemon=True).start()
socketserver.TCPServer.allow_reuse_address = True
http.server.ThreadingHTTPServer(("203.0.113.10", 80), Site).serve_forever()
