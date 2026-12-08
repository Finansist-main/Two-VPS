// Пробник UDP: отправляет пакет на адрес и порт, печатает ответ (адрес, который видит сайт). Нет ответа = код 1.
using System; using System.Net; using System.Net.Sockets; using System.Text;
class P {
    static int Main(string[] a) {
        try {
            var u = new UdpClient(); u.Client.ReceiveTimeout = 4000;
            var b = Encoding.ASCII.GetBytes("x"); u.Send(b, b.Length, a[0], int.Parse(a[1]));
            IPEndPoint ep = null; Console.Write(Encoding.ASCII.GetString(u.Receive(ref ep)).Trim()); return 0;
        } catch { return 1; }
    }
}
