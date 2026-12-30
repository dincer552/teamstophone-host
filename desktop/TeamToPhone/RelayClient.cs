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
    /// Outbound-only TLS WebSocket client. Message payloads are encrypted before they reach the Relay.
    /// </summary>
    public sealed class RelayClient : IDisposable
    {
        readonly TeamsStore store;
        readonly HttpServer dataApi;
        readonly string relayUrl;
        readonly object sendLock = new object();
        readonly JavaScriptSerializer json;
        readonly HashSet<string> connectedDevices = new HashSet<string>();
        readonly Dictionary<string, Queue<string>> replayOrder = new Dictionary<string, Queue<string>>();
        readonly Dictionary<string, HashSet<string>> replaySeen = new Dictionary<string, HashSet<string>>();
        readonly Dictionary<string, Queue<string>> requestOrder = new Dictionary<string, Queue<string>>();
        readonly Dictionary<string, HashSet<string>> requestSeen = new Dictionary<string, HashSet<string>>();
        readonly Dictionary<string, Queue<string>> connectNonceOrder = new Dictionary<string, Queue<string>>();
        readonly Dictionary<string, HashSet<string>> connectNonceSeen = new Dictionary<string, HashSet<string>>();
        Thread worker;
        ClientWebSocket activeSocket;
        volatile bool stopping;
        string enrollmentToken;
        string hostId;
        string hostCredential;
        string pairId;
        string pairSecret;
        long lastNotifiedUpdate;

        public event Action<string> StatusChanged;
        public event Action<string, string> CredentialsReceived;

        public RelayClient(TeamsStore source, string url, string enrollment, string existingHostId,
            string existingCredential, string existingPairId, string existingPairSecret)
        {
            store = source;
            dataApi = new HttpServer(source, "");
            relayUrl = url;
            enrollmentToken = enrollment ?? "";
            hostId = existingHostId ?? "";
            hostCredential = existingCredential ?? "";
            pairId = existingPairId ?? "";
            pairSecret = existingPairSecret ?? "";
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
            lock (connectedDevices) connectedDevices.Clear();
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
                        SetStatus("Relay bağlantısı kuruldu; Host kimliği doğrulanıyor.");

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
                    lock (connectedDevices) connectedDevices.Clear();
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
                if (string.IsNullOrEmpty(newId))
                    throw new InvalidDataException("Relay yanıtında Host kimliği yok.");

                if (type == "host.registered" && string.IsNullOrEmpty(credential))
                    throw new InvalidDataException("Relay ilk kayıtta Host kimlik bilgisi döndürmedi.");

                if (type == "host.ready" && !string.IsNullOrEmpty(hostId) && newId != hostId)
                    throw new InvalidDataException("Relay farklı bir Host kimliği döndürdü.");

                hostId = newId;
                if (!string.IsNullOrEmpty(credential))
                {
                    hostCredential = credential;
                    enrollmentToken = "";
                    Action<string, string> callback = CredentialsReceived;
                    if (callback != null) callback(hostId, hostCredential);
                }
                SetStatus("Relay bağlı · Host kimliği doğrulandı");
                RegisterPairing(socket);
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
                // Compatibility response for health checks only; application data must use E2E envelopes.
                string requestId = Value(item, "requestId");
                Send(socket, "{\"type\":\"response\",\"requestId\":" +
                    HttpServer.JsonStr(requestId) + ",\"ok\":false,\"error\":\"encrypted_device_channel_required\"}");
                return;
            }

            if (type == "device.connect")
            {
                HandleDeviceConnect(socket, item);
                return;
            }

            if (type == "device.request")
            {
                HandleDeviceRequest(socket, item);
                return;
            }

            if (type == "device.disconnect")
            {
                string disconnectedId = Value(item, "deviceId");
                lock (connectedDevices) connectedDevices.Remove(disconnectedId);
                return;
            }

            if (type == "ping")
            {
                Send(socket, "{\"type\":\"pong\",\"time\":" +
                    ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds).ToString(
                        System.Globalization.CultureInfo.InvariantCulture) + "}");
                return;
            }

            if (type == "error")
            {
                string errorText = Value(item, "message");
                SetStatus("Relay bildirimi: " + (string.IsNullOrEmpty(errorText) ? "işlem reddedildi" : errorText));
            }
        }

        void RegisterPairing(ClientWebSocket socket)
        {
            if (!string.IsNullOrEmpty(pairId) && !string.IsNullOrEmpty(pairSecret))
            {
                Send(socket, "{\"type\":\"host.pairing.ready\",\"protocol\":1,\"hostId\":" +
                    HttpServer.JsonStr(hostId) + ",\"pairId\":" + HttpServer.JsonStr(pairId) + "}");
            }
        }

        void HandleDeviceConnect(ClientWebSocket socket, Dictionary<string, object> item)
        {
            string deviceId = Value(item, "deviceId");
            string connectionId = Value(item, "connectionId");
            string incomingPairId = Value(item, "pairId");
            string nonce = Value(item, "nonce");
            string proof = Value(item, "proof");
            bool accepted = false;

            if (!string.IsNullOrEmpty(pairSecret) && incomingPairId == pairId &&
                !string.IsNullOrEmpty(deviceId) && IsValidNonce(nonce))
            {
                string signed = "TTP1|device-connect|" + hostId + "|" + pairId + "|" + deviceId + "|" + nonce;
                accepted = RelayCrypto.VerifyProof(pairSecret, signed, proof) &&
                    RememberBounded(connectNonceOrder, connectNonceSeen, deviceId, nonce, 512);
            }

            string responseProof = "";
            if (accepted)
            {
                string signed = "TTP1|host-accept|" + hostId + "|" + pairId + "|" + deviceId + "|" + nonce;
                responseProof = RelayCrypto.CreateProof(pairSecret, signed);
                lock (connectedDevices) connectedDevices.Add(deviceId);
                SetStatus("Relay bağlı · Eşleştirilmiş telefon bağlantı kurdu.");
            }

            Send(socket, "{\"type\":\"host.device.auth.result\",\"protocol\":1,\"hostId\":" +
                HttpServer.JsonStr(hostId) + ",\"connectionId\":" + HttpServer.JsonStr(connectionId) +
                ",\"deviceId\":" + HttpServer.JsonStr(deviceId) +
                ",\"accepted\":" + (accepted ? "true" : "false") +
                ",\"nonce\":" + HttpServer.JsonStr(nonce) +
                ",\"proof\":" + HttpServer.JsonStr(responseProof) + "}");
        }

        void HandleDeviceRequest(ClientWebSocket socket, Dictionary<string, object> item)
        {
            string deviceId = Value(item, "deviceId");
            string incomingPairId = Value(item, "pairId");
            lock (connectedDevices)
            {
                if (!connectedDevices.Contains(deviceId)) return;
            }
            if (incomingPairId != pairId || string.IsNullOrEmpty(pairSecret)) return;

            Dictionary<string, object> envelope;
            object envelopeValue;
            if (!item.TryGetValue("envelope", out envelopeValue) ||
                (envelope = envelopeValue as Dictionary<string, object>) == null) return;

            string mac = Value(envelope, "mac");
            if (string.IsNullOrEmpty(mac)) return;

            string plain;
            try
            {
                plain = RelayCrypto.DecryptJson(envelope, pairId, deviceId, pairSecret);
            }
            catch
            {
                return;
            }
            if (!RememberEnvelope(deviceId, mac)) return;

            Dictionary<string, object> request;
            try { request = json.Deserialize<Dictionary<string, object>>(plain); }
            catch { return; }
            if (request == null) return;

            string requestId = Value(request, "requestId");
            string operation = Value(request, "operation");
            if (string.IsNullOrEmpty(requestId) ||
                !RememberBounded(requestOrder, requestSeen, deviceId, requestId, 1024)) return;

            string response;
            if (operation == "state.get")
            {
                response = "{\"type\":\"response\",\"requestId\":" +
                    HttpServer.JsonStr(requestId) + ",\"ok\":true,\"payload\":" +
                    dataApi.ExportStateJson() + "}";
            }
            else if (operation == "messages.get")
            {
                string chat = Value(request, "chatId");
                string before = Value(request, "before");
                int limit = 60;
                object limitValue;
                if (request.TryGetValue("limit", out limitValue))
                {
                    int parsed;
                    if (int.TryParse(Convert.ToString(limitValue), out parsed)) limit = parsed;
                }
                if (limit < 1) limit = 60;
                if (limit > 300) limit = 300;
                response = "{\"type\":\"response\",\"requestId\":" +
                    HttpServer.JsonStr(requestId) + ",\"ok\":true,\"payload\":" +
                    dataApi.ExportMessagesJson(chat, before, limit) + "}";
            }
            else
            {
                response = "{\"type\":\"response\",\"requestId\":" +
                    HttpServer.JsonStr(requestId) + ",\"ok\":false,\"error\":\"unsupported_operation\"}";
            }

            SendEncrypted(socket, deviceId, response);
        }

        bool RememberEnvelope(string deviceId, string mac)
        {
            return RememberBounded(replayOrder, replaySeen, deviceId, mac, 1024);
        }

        static bool RememberBounded(Dictionary<string, Queue<string>> orders,
            Dictionary<string, HashSet<string>> sets, string scope, string value, int maximum)
        {
            lock (sets)
            {
                HashSet<string> seen;
                Queue<string> order;
                if (!sets.TryGetValue(scope, out seen))
                {
                    seen = new HashSet<string>();
                    order = new Queue<string>();
                    sets[scope] = seen;
                    orders[scope] = order;
                }
                else order = orders[scope];

                if (!seen.Add(value)) return false;
                order.Enqueue(value);
                while (order.Count > maximum)
                {
                    string old = order.Dequeue();
                    seen.Remove(old);
                }
                return true;
            }
        }

        static bool IsValidNonce(string value)
        {
            try
            {
                byte[] nonce = RelayCrypto.Base64UrlDecode(value);
                return nonce.Length >= 16 && nonce.Length <= 64;
            }
            catch { return false; }
        }

        void SendEncrypted(ClientWebSocket socket, string deviceId, string plaintext)
        {
            string envelope = RelayCrypto.EncryptJson(plaintext, pairId, deviceId, pairSecret);
            Send(socket, "{\"type\":\"host.data\",\"hostId\":" + HttpServer.JsonStr(hostId) +
                ",\"pairId\":" + HttpServer.JsonStr(pairId) +
                ",\"deviceId\":" + HttpServer.JsonStr(deviceId) +
                ",\"envelope\":" + envelope + "}");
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
                string plain = "{\"type\":\"snapshot.changed\",\"updatedAt\":" +
                    updated.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
                string[] devices;
                lock (connectedDevices)
                {
                    devices = new string[connectedDevices.Count];
                    connectedDevices.CopyTo(devices);
                }
                foreach (string deviceId in devices)
                    SendEncrypted(socket, deviceId, plain);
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