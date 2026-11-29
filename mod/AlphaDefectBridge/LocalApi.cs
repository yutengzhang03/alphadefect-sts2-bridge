using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AlphaDefectBridge;

/// <summary>Loopback-only diagnostic/control endpoint; all mutations are queued to the game thread.</summary>
internal static class LocalApi
{
    public static void Start(Func<string> status, Action<string> control, Action<string> log)
    {
        var listener = new TcpListener(IPAddress.Loopback, 18741);
        listener.Start();
        _ = Task.Run(async () => {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync();
                _ = Task.Run(async () => {
                    using (client)
                    {
                        client.ReceiveTimeout = client.SendTimeout = 3000;
                        try
                        {
                            using var stream = client.GetStream();
                            using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
                            var request = await reader.ReadLineAsync();
                            if (request == null) return;
                            string? line; int length = 0; bool externalOrigin = false;
                            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                            {
                                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                    int.TryParse(line[15..].Trim(), out length);
                                if (line.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase)) externalOrigin = true;
                            }
                            int code = 200; string payload;
                            if (request.StartsWith("GET /status ")) payload = status();
                            else if (request.StartsWith("POST /control ") && !externalOrigin && length > 0 && length < 2048)
                            {
                                var body = new char[length]; var received = 0;
                                while (received < length) { int n = await reader.ReadAsync(body.AsMemory(received)); if (n == 0) break; received += n; }
                                using var json = JsonDocument.Parse(new string(body, 0, received));
                                var command = json.RootElement.GetProperty("command").GetString() ?? "";
                                if (command is not ("auto" or "toggle" or "pause" or "step" or "recommend")) throw new ArgumentException("Unknown command");
                                control(command); payload = "{\"queued\":true}";
                            }
                            else { code = 404; payload = "{\"error\":\"Not found\"}"; }
                            var data = Encoding.UTF8.GetBytes(payload);
                            var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(headers); await stream.WriteAsync(data);
                        }
                        catch (Exception ex) { log("Local API: " + ex.Message); }
                    }
                });
            }
        });
    }
}
