using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace TeamToPhone
{
    /// <summary>
    /// Outbound-only TLS WebSocket client for the TeamToPhone Relay.
    /// It never opens an inbound listener and never logs message contents or credentials.
    /// </summary>
    public sealed class RelayClient : IDisposable
    {
        readonly TeamsStore store;
        readonly HttpServer dataApi;
        readonly string relayUrl;
        readonly object sendLock = new object();
        readonly JavaScriptSerializer json;
        Thread worker;
        ClientWebSocket activeSocket;
        volatile bool stopping;
        string enrollmentToken;
        string hostId;
        string hostCredential;
        long lastNotifiedUpdate;

        public event Action<string> StatusChanged;
        public event Action<string, string> CredentialsReceived;

        public RelayClient(TeamsStore source, string url, string enrollment, string existingHostId, string existingCredential)
        {
            store = source;
            dataApi = new HttpServer(source, "");
            relayUrl = url;
            enrollmentToken = enrollment ?? "";
            hostId = existingHostId ?? "";
            hostCredential = existingCredential ?? "";
            json = new JavaScriptSerializer();
            json.MaxJsonLength = 2 * 1024 * 1024;
        }

        public bool IsConnected
        {
            get
            {
                ClientWebSocket socket = activeSocket;
                return socket != null && socket.State == WebSocketState.Open;
            }
        }

        public string HostId { get { return hostId; } }

        public void Start()
        {
            if (worker != null) return;
            stopping = false;
            worker = new Thread(Run);
            worker.IsBackground = true;
            worker.Name = "TeamToPhone Relay";
            worker.Start();
        }

        public void Stop()
        {
            stopping = true;
            try
            {
                ClientWebSocket socket = activeSocket;
                if (socket != null) socket.Abort();
            }
            catch { }
            try
            {
                if (worker != null && worker.IsAlive && Thread.CurrentThread != worker)
                    worker.Join(3000);
            }
            catch { }
            worker = null;
        }

        void Run()
        {
            int retrySeconds = 2;
            while (!stopping)
            {
                try
                {
                    using (ClientWebSocket socket = new ClientWebSocket())
                    {
                        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                        activeSocket = socket;
                        Uri endpoint = BuildEndpoint(relayUrl);
                        socket.ConnectAsync(endpoint, CancellationToken.None).Wait(15000);
                        retrySeconds = 2;
                        SetStatus("Relay bağlantısı kuruldu; kimlik doğrulanıyor.");

                        if (!string.IsNullOrEmpty(hostId) && !string.IsNullOrEmpty(hostCredential))
                        {
                            Send(socket, "{\"type\":\"host.resume\",\"protocol\":1,\"hostId\":" +
                                HttpServer.JsonStr(hostId) + ",\"credential\":" +
                                HttpServer.JsonStr(hostCredential) + "}");
                        }
                        else
                        {
                            if (string.IsNullOrEmpty(enrollmentToken))
                                throw new InvalidOperationException("İlk kayıt için Relay kayıt anahtarı gerekli.");
                            Send(socket, "{\"type\":\"host.register\",\"protocol\":1,\"enrollmentToken\":" +
                                HttpServer.JsonStr(enrollmentToken) + "}");
                        }

                        while (!stopping && socket.State == WebSocketState.Open)
                        {
                            string message = Receive(socket);
                            if (message == null) break;
                            HandleMessage(socket, message);
                        }
                    }
                }
                catch (Exception ex)
                {
                    string reason = ex.GetBaseException().Message;
                    if (reason.Length > 180) reason = reason.Substring(0, 180);
                    SetStatus("Relay bağlantısı bekleniyor: " + reason);
                }
                finally
                {
                    activeSocket = null;
                }

                if (!stopping)
                {
                    SetStatus("Relay yeniden bağlantı deniyor.");
                    int waited = 0;
                    while (!stopping && waited < retrySeconds * 1000)
                    {
                        Thread.Sleep(250);
                        waited += 250;
                    }
                    retrySeconds = Math.Min(retrySeconds * 2, 60);
                }
            }
            SetStatus("Relay bağlantısı durduruldu.");
        }

        static Uri BuildEndpoint(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException("Relay adresi girilmemiş.");
            Uri baseUri;
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out baseUri))
                throw new InvalidOperationException("Relay adresi geçersiz.");
            if (!string.Equals(baseUri.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Relay bağlantısı yalnızca wss:// kullanabilir.");
            if (string.IsNullOrEmpty(baseUri.Host))
                throw new InvalidOperationException("Relay sunucu adı geçersiz.");
            string path = baseUri.AbsolutePath;
            if (path == "/" || string.IsNullOrEmpty(path)) path = "/v1/host";
            else if (!path.EndsWith("/v1/host", StringComparison.OrdinalIgnoreCase))
                path = path.TrimEnd('/') + "/v1/host";
            UriBuilder builder = new UriBuilder(baseUri);
            builder.Path = path;
            return builder.Uri;
        }

        string Receive(ClientWebSocket socket)
        {
            using (MemoryStream output = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                WebSocketReceiveResult result;
                do
                {
                    result = socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None).Result;
                    if (result.MessageType == WebSocketMessageType.Close) return null;
                    if (result.MessageType != WebSocketMessageType.Text)
                        throw new InvalidDataException("Relay yalnızca metin protokol mesajı gönderebilir.");
                    if (output.Length + result.Count > 2 * 1024 * 1024)
                        throw new InvalidDataException("Relay protokol mesajı izin verilen boyutu aşıyor.");
                    output.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);
                return Encoding.UTF8.GetString(output.ToArray());
            }
        }

        void HandleMessage(ClientWebSocket socket, string message)
        {
            Dictionary<string, object> item = json.Deserialize<Dictionary<string, object>>(message);
            if (item == null) throw new InvalidDataException("Relay mesajı çözümlenemedi.");
            string type = Value(item, "type");

            if (type == "host.registered" || type == "host.ready")
            {
                string newId = Value(item, "hostId");
                string credential = Value(item, "credential");
                if (!string.IsNullOrEmpty(newId)) hostId = newId;
                if (!string.IsNullOrEmpty(credential))
                {
                    hostCredential = credential;
                    enrollmentToken = "";
                    Action<string, string> callback = CredentialsReceived;
                    if (callback != null) callback(hostId, hostCredential);
                }
                SetStatus("Relay bağlı · Host kimliği doğrulandı" +
                    (string.IsNullOrEmpty(hostId) ? "" : " · " + hostId));
                NotifySnapshotChanged(socket);
                return;
            }

            if (type == "auth.failed")
            {
                string error = Value(item, "error");
                throw new InvalidOperationException(string.IsNullOrEmpty(error) ? "Relay kimlik doğrulamasını reddetti." : error);
            }

            if (type == "request")
            {
                HandleRequest(socket, item);
                return;
            }

            if (type == "ping")
            {
                Send(socket, "{\"type\":\"pong\",\"time\":" +
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString() + "}");
                return;
            }

            if (type == "pairing.updated")
            {
                // Pairing metadata is handled by a later UI phase; do not log its contents.
                SetStatus("Relay bağlı · Cihaz eşleştirme durumu güncellendi.");
                return;
            }

            if (type == "error")
            {
                string errorText = Value(item, "message");
                SetStatus("Relay bildirimi: " + (string.IsNullOrEmpty(errorText) ? "işlem reddedildi" : errorText));
            }
        }

        void HandleRequest(ClientWebSocket socket, Dictionary<string, object> item)
        {
            string requestId = Value(item, "requestId");
            string operation = Value(item, "operation");
            if (string.IsNullOrEmpty(requestId))
                throw new InvalidDataException("Relay isteğinde requestId yok.");

            string payload;
            if (operation == "state.get")
            {
                payload = dataApi.ExportStateJson();
            }
            else if (operation == "messages.get")
            {
                string chat = Value(item, "chatId");
                string before = Value(item, "before");
                int limit = 60;
                object limitValue;
                if (item.TryGetValue("limit", out limitValue))
                {
                    int parsed;
                    if (int.TryParse(Convert.ToString(limitValue), out parsed)) limit = parsed;
                }
                if (limit < 1) limit = 60;
                if (limit > 300) limit = 300;
                payload = dataApi.ExportMessagesJson(chat, before, limit);
            }
            else
            {
                Send(socket, "{\"type\":\"response\",\"requestId\":" +
                    HttpServer.JsonStr(requestId) + ",\"ok\":false,\"error\":\"unsupported_operation\"}");
                return;
            }

            Send(socket, "{\"type\":\"response\",\"requestId\":" +
                HttpServer.JsonStr(requestId) + ",\"ok\":true,\"payload\":" + payload + "}");
        }

        public void NotifySnapshotChanged()
        {
            ClientWebSocket socket = activeSocket;
            if (socket == null || socket.State != WebSocketState.Open) return;
            NotifySnapshotChanged(socket);
        }

        void NotifySnapshotChanged(ClientWebSocket socket)
        {
            try
            {
                long updated = store.Current.UpdatedAt;
                if (updated <= 0 || updated == lastNotifiedUpdate) return;
                Send(socket, "{\"type\":\"host.snapshot.changed\",\"updatedAt\":" +
                    updated.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}");
                lastNotifiedUpdate = updated;
            }
            catch { }
        }

        void Send(ClientWebSocket socket, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            lock (sendLock)
            {
                if (socket.State != WebSocketState.Open)
                    throw new WebSocketException("Relay WebSocket açık değil.");
                socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true,
                    CancellationToken.None).Wait(15000);
            }
        }

        static string Value(Dictionary<string, object> item, string key)
        {
            object value;
            if (!item.TryGetValue(key, out value) || value == null) return "";
            return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        void SetStatus(string value)
        {
            Action<string> callback = StatusChanged;
            if (callback != null)
            {
                try { callback(value); } catch { }
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}