using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BypassSoftware
{
    internal sealed class ChatGptPlan
    {
        private const string Issuer = "https://auth.openai.com";
        private const string Resource = "https://api.openai.com/v1";
        private const string PlanScope = "chatgpt.tokens.use.direct";
        private const string CallbackPath = "/auth/callback";
        private const string WorkspaceDenied = "3p_login_workspace_scope_denied";
        private const string WorkspaceHelp = "OpenAI restricted this registration to its workspace. Use Add account to connect a different personal account or workspace.";
        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private readonly string settingsPath;
        private readonly string legacySettingsPath;
        private readonly Action<string> openBrowser;
        private Settings settings;

        public ChatGptPlan() : this(Path.Combine(ChatPreferences.DataDirectory, "chatgpt.dat"), null, AppPaths.IsPortable ? null : LegacySettingsPath()) { }

        internal ChatGptPlan(string path, Action<string> openBrowser = null, string legacyPath = null)
        {
            settingsPath = path;
            legacySettingsPath = legacyPath;
            this.openBrowser = openBrowser ?? (url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }));
            settings = ReadSettings();
        }

        private static string LegacySettingsPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Niilit", "chatgpt.dat");
        }

        private Settings ReadSettings()
        {
            if (File.Exists(settingsPath))
            {
                bool wasProtected;
                var loaded = LoadSettingsFile(settingsPath, out wasProtected);
                if (wasProtected != !AppPaths.IsPortable)
                {
                    try { Save(loaded); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                return loaded;
            }
            if (!String.IsNullOrEmpty(legacySettingsPath) && File.Exists(legacySettingsPath))
            {
                try
                {
                    bool ignored;
                    var migrated = LoadSettingsFile(legacySettingsPath, out ignored);
                    Save(migrated);
                    return migrated;
                }
                catch (CryptographicException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            return new Settings();
        }

        private static Settings LoadSettingsFile(string path, out bool wasProtected)
        {
            byte[] raw;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var bytes = new MemoryStream())
            {
                file.CopyTo(bytes);
                raw = bytes.ToArray();
            }
            bool portable = IsPortableJson(raw);
            wasProtected = !portable;
            byte[] data = portable ? raw : ProtectedData.Unprotect(raw, null, DataProtectionScope.CurrentUser);
            var saved = new JavaScriptSerializer().Deserialize<Settings>(Encoding.UTF8.GetString(data)) ?? new Settings();
            // Version 1.9 stored just one account in this same encrypted file.
            if (saved.Profile != null)
            {
                saved.Profiles = new[] { saved.Profile };
                saved.ActiveClientId = saved.Profile.ClientId;
                saved.Profile = null;
            }
            if (saved.Profiles == null) saved.Profiles = new Profile[0];
            return saved;
        }

        private static bool IsPortableJson(byte[] bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                byte value = bytes[i];
                if (value == ' ' || value == '\t' || value == '\r' || value == '\n') continue;
                return value == '{';
            }
            return false;
        }

        private Profile Active { get { return settings.Profiles.FirstOrDefault(profile => profile.ClientId == settings.ActiveClientId); } }
        public bool Connected { get { return Active != null && Active.CanUsePlan; } }
        public bool SignedIn { get { return Active != null && Active.SignedIn; } }
        public string ActiveClientId { get { return settings.ActiveClientId; } }
        public Profile[] Accounts { get { return settings.Profiles; } }

        public async Task Select(string clientId, CancellationToken cancellation)
        {
            using (await LockSettings(cancellation))
            {
                var saved = ReadSettings();
                if (!saved.Profiles.Any(profile => profile.ClientId == clientId)) throw new InvalidOperationException("This ChatGPT account is no longer saved on this PC.");
                saved.ActiveClientId = clientId;
                Save(saved);
            }
        }

        public async Task<bool> SignOut(CancellationToken cancellation)
        {
            string clientId = ActiveClientId;
            using (await LockSettings(cancellation))
            {
                var saved = ReadSettings();
                var profile = saved.Profiles.FirstOrDefault(item => item.ClientId == clientId);
                if (profile == null) return true;
                bool revoked = String.IsNullOrEmpty(profile.RefreshToken);
                try
                {
                    if (!revoked)
                    {
                        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                        {
                            deadline.CancelAfter(TimeSpan.FromSeconds(12));
                            revoked = await Revoke(profile, deadline.Token);
                        }
                    }
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) { }
                finally { ClearTokens(saved, profile); }
                return revoked;
            }
        }

        private static async Task<bool> Revoke(Profile profile, CancellationToken cancellation)
        {
            Uri endpoint;
            using (var discovery = await Http.GetAsync(Issuer + "/.well-known/openid-configuration", cancellation))
            {
                discovery.EnsureSuccessStatusCode();
                string url = Value(Json(await discovery.Content.ReadAsStringAsync()), "revocation_endpoint");
                if (!Uri.TryCreate(url, UriKind.Absolute, out endpoint) || endpoint.GetLeftPart(UriPartial.Authority) != Issuer || endpoint.UserInfo.Length != 0)
                    return false;
            }
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using (var form = new FormUrlEncodedContent(new Dictionary<string, string> {
                        { "client_id", profile.ClientId }, { "token", profile.RefreshToken }, { "token_type_hint", "refresh_token" }
                    }))
                    using (var response = await Http.PostAsync(endpoint, form, cancellation))
                    {
                        if (response.IsSuccessStatusCode) return true;
                        if ((int)response.StatusCode < 500) return false;
                    }
                }
                catch (HttpRequestException) { }
                if (attempt == 0) await Task.Delay(300, cancellation);
            }
            return false;
        }

        private void ClearTokens(Settings saved, Profile profile)
        {
            profile.AccessToken = profile.RefreshToken = profile.IdToken = profile.Scope = null;
            profile.ExpiresUtc = DateTime.MinValue;
            Save(saved);
        }

        private async Task<FileStream> LockSettings(CancellationToken cancellation)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
            var clock = Stopwatch.StartNew();
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                try { return new FileStream(settingsPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException)
                {
                    if (clock.ElapsedMilliseconds >= 15000) throw;
                }
                await Task.Delay(125, cancellation);
            }
        }

        internal enum SignInStage { Starting, WaitingForBrowser, ExchangingCode, VerifyingAccount }

        public async Task Connect(bool addAccount, Action<SignInStage> report, CancellationToken cancellation)
        {
            Profile previous = addAccount ? null : Active;
            report(SignInStage.Starting);
            var discovery = await Discover(cancellation);
            using (await LockSettings(cancellation))
            {
                var saved = ReadSettings();
                if (String.IsNullOrEmpty(saved.HostId))
                {
                    saved.HostId = "urn:uuid:" + Guid.NewGuid();
                    Save(saved);
                }
            }
            string hostId = ReadSettings().HostId;
            string state = RandomValue();
            string nonce = RandomValue();
            string verifier = RandomValue();
            string challenge;
            using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            BrowserCallback callback;
            string redirect = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + CallbackPath;
            try
            {
                var parameters = new Dictionary<string, string>
                {
                    { "client_id", previous == null ? "dynamic_agent_client" : previous.ClientId },
                    { "ext_agent_host_id", hostId }, { "response_type", "code" }, { "redirect_uri", redirect },
                    { "scope", "openid profile email offline_access resource.invoke " + PlanScope },
                    { "resource", Resource }, { "state", state }, { "nonce", nonce },
                    { "code_challenge_method", "S256" }, { "code_challenge", challenge }
                };
                if (previous == null)
                {
                    parameters.Add("agent_name_hint", "Bypass Software");
                    if (addAccount) parameters.Add("prompt", "select_account");
                }
                else
                {
                    if (!String.IsNullOrEmpty(previous.Email)) parameters.Add("login_hint", previous.Email);
                    if (previous.SignedIn && !previous.CanUsePlan) parameters.Add("prompt", "consent");
                }
                string query = String.Join("&", parameters.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
                report(SignInStage.WaitingForBrowser);
                openBrowser(discovery.Authorize.AbsoluteUri + "?" + query);
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    deadline.CancelAfter(TimeSpan.FromMinutes(5));
                    string host = new Uri(redirect).Authority;
                    try { callback = await Task.Run(() => ReadCallback(listener, state, host, deadline.Token), deadline.Token); }
                    catch (OperationCanceledException)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        throw new InvalidOperationException("Bypass Software did not receive the browser callback. Start sign-in again from this window.");
                    }
                }
            }
            finally { listener.Stop(); }

            using (callback)
            using (var verification = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                verification.CancelAfter(TimeSpan.FromSeconds(35));
                try
                {
                    var fields = callback.Fields;
                    string signInError;
                    if (fields.TryGetValue("error", out signInError))
                    {
                        string description;
                        fields.TryGetValue("error_description", out description);
                        if (signInError == WorkspaceDenied ||
                            (description != null && (description.IndexOf(WorkspaceDenied, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            description.IndexOf("only available to members of its workspace", StringComparison.OrdinalIgnoreCase) >= 0)))
                            throw new InvalidOperationException(WorkspaceHelp);
                        throw new InvalidOperationException(previous == null
                            ? "OpenAI did not complete sign-in. Check the browser message for details and try again."
                            : "OpenAI did not complete sign-in. Use Add account to connect a different account or workspace.");
                    }
                    string code;
                    if (!fields.TryGetValue("code", out code) || code.Length == 0)
                        throw new InvalidOperationException("OpenAI returned without a sign-in code. Try signing in again.");
                    string clientId;
                    fields.TryGetValue("client_id", out clientId);
                    if (previous != null)
                    {
                        if (!String.IsNullOrEmpty(clientId) && clientId != previous.ClientId)
                            throw new InvalidOperationException("OpenAI returned a different account registration. Use Add account to connect it.");
                        clientId = previous.ClientId;
                    }
                    if (String.IsNullOrEmpty(clientId) || clientId == "dynamic_agent_client" || clientId.Length > 200 ||
                        clientId.Any(character => !(Char.IsLetterOrDigit(character) || character == '_' || character == '-')))
                        throw new InvalidOperationException("The browser did not return a valid Bypass Software registration. Try signing in again.");

                    report(SignInStage.ExchangingCode);
                    if (previous == null) await SaveRegistration(clientId, verification.Token);
                    var token = await Exchange(new Dictionary<string, string>
                    {
                        { "grant_type", "authorization_code" }, { "client_id", clientId }, { "code", code },
                        { "code_verifier", verifier }, { "redirect_uri", redirect }, { "resource", Resource }
                    }, verification.Token, discovery.Token);
                    report(SignInStage.VerifyingAccount);
                    var identity = await VerifyIdentity(Value(token, "id_token"), clientId, nonce, discovery.Keys, verification.Token);
                    if (previous != null && !String.IsNullOrEmpty(previous.Subject) && previous.Subject != Value(identity, "sub"))
                        throw new InvalidOperationException("Choose the previously connected account or use Add account.");
                    var profile = new Profile { ClientId = clientId, Subject = Value(identity, "sub"), Email = Value(identity, "email"), IdToken = Value(token, "id_token") };
                    using (await LockSettings(verification.Token))
                    {
                        verification.Token.ThrowIfCancellationRequested();
                        SaveTokens(ReadSettings(), profile, token, false);
                    }
                    callback.Complete(Connected ? "Connected to Bypass Software" : "Signed in to Bypass Software",
                        Connected ? "Your account is verified and saved. Return to Bypass Software to load your models." : "Return to Bypass Software to enable ChatGPT plan usage.", true);
                }
                catch (OperationCanceledException)
                {
                    string reason = cancellation.IsCancellationRequested ? "You canceled sign-in in Bypass Software." : "OpenAI did not finish verification in time. Retry from Bypass Software.";
                    callback.Complete("Sign-in did not finish", reason, false);
                    if (cancellation.IsCancellationRequested) throw;
                    throw new InvalidOperationException(reason);
                }
                catch (Exception error)
                {
                    callback.Complete("Bypass Software could not sign in", ConnectionError(error), false);
                    throw;
                }
            }
        }

        private async Task SaveRegistration(string clientId, CancellationToken cancellation)
        {
            using (await LockSettings(cancellation))
            {
                var saved = ReadSettings();
                if (saved.Profiles.Any(profile => profile.ClientId == clientId)) return;
                saved.Profiles = saved.Profiles.Concat(new[] { new Profile { ClientId = clientId } }).ToArray();
                if (String.IsNullOrEmpty(saved.ActiveClientId)) saved.ActiveClientId = clientId;
                Save(saved);
            }
        }

        internal static string ConnectionError(Exception error)
        {
            if (error is TokenExchangeFailure) return error.Message;
            if (error is HttpRequestException)
            {
                var network = error.GetBaseException() as WebException ?? error.InnerException as WebException;
                if (network != null)
                {
                    if (network.Status == WebExceptionStatus.TrustFailure || network.Status == WebExceptionStatus.SecureChannelFailure)
                        return "Windows could not establish a secure connection to OpenAI.";
                    if (network.Status == WebExceptionStatus.NameResolutionFailure || network.Status == WebExceptionStatus.ProxyNameResolutionFailure)
                        return "Windows could not look up the OpenAI sign-in server or its proxy.";
                    return "Bypass Software could not complete the OpenAI request (" + network.Status + "). Try again.";
                }
                return "Bypass Software could not complete the OpenAI network request. Try again.";
            }
            if (error is SocketException) return "Bypass Software could not open or read its local browser callback. Try signing in again.";
            if (error is System.ComponentModel.Win32Exception) return "Bypass Software could not open your default browser.";
            if (error is IOException || error is UnauthorizedAccessException) return "Bypass Software could not read or save its local ChatGPT account settings.";
            if (error is CryptographicException) return "Bypass Software could not verify or protect the ChatGPT account on this PC.";
            if (error is InvalidOperationException) return error.Message;
            return "Bypass Software did not finish connecting your ChatGPT account. Try again from the app.";
        }

        private static async Task<Discovery> Discover(CancellationToken cancellation)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    using (var response = await Http.GetAsync(Issuer + "/.well-known/openid-configuration", deadline.Token))
                    {
                        CheckSignInResponse(response, "load sign-in settings");
                        var fields = Json(await response.Content.ReadAsStringAsync());
                        if (Value(fields, "issuer") != Issuer) throw new InvalidOperationException("Bypass Software could not verify OpenAI’s sign-in server.");
                        return new Discovery(TrustedEndpoint(fields, "authorization_endpoint"), TrustedEndpoint(fields, "token_endpoint"), TrustedEndpoint(fields, "jwks_uri"));
                    }
                }
                catch (OperationCanceledException)
                {
                    cancellation.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("OpenAI sign-in settings took too long to load. Check your connection and try again.");
                }
            }
        }

        private static void CheckSignInResponse(HttpResponseMessage response, string step)
        {
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("Bypass Software could not " + step + ". OpenAI returned HTTP " + (int)response.StatusCode + ".");
        }

        private static Uri TrustedEndpoint(Dictionary<string, object> fields, string key)
        {
            Uri target;
            if (!Uri.TryCreate(Value(fields, key), UriKind.Absolute, out target) || target.GetLeftPart(UriPartial.Authority) != Issuer ||
                target.UserInfo.Length != 0 || target.Query.Length != 0 || target.Fragment.Length != 0)
                throw new InvalidOperationException("Bypass Software could not verify an OpenAI sign-in endpoint.");
            return target;
        }

        private static BrowserCallback ReadCallback(TcpListener listener, string state, string host, CancellationToken cancellation)
        {
            using (cancellation.Register(listener.Stop))
            {
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    TcpClient client;
                    try { client = listener.AcceptTcpClient(); }
                    catch (SocketException) { cancellation.ThrowIfCancellationRequested(); throw; }
                    catch (InvalidOperationException) { cancellation.ThrowIfCancellationRequested(); throw; }
                    bool transferred = false;
                    using (cancellation.Register(client.Close))
                    {
                        try
                        {
                            client.ReceiveTimeout = 1200;
                            client.SendTimeout = 1200;
                            NetworkStream stream = client.GetStream();
                            var headers = new StringBuilder();
                            bool complete = false;
                            var clock = Stopwatch.StartNew();
                            while (headers.Length < 8192 && clock.ElapsedMilliseconds < 3500)
                            {
                                int next = stream.ReadByte();
                                if (next < 0) break;
                                headers.Append((char)next);
                                int end = headers.Length;
                                if (end >= 4 && headers[end - 4] == '\r' && headers[end - 3] == '\n' &&
                                    headers[end - 2] == '\r' && headers[end - 1] == '\n') { complete = true; break; }
                            }
                            string[] lines = headers.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
                            string[] line = lines[0].Split(' ');
                            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
                            bool valid = complete && line.Length == 3 && line[0] == "GET" && line[1].StartsWith(CallbackPath + "?", StringComparison.Ordinal) &&
                                lines.Count(item => item.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) == 1 &&
                                lines.Any(item => item.StartsWith("Host:", StringComparison.OrdinalIgnoreCase) && item.Substring(5).Trim() == host);
                            if (valid)
                            {
                                foreach (string part in line[1].Substring(CallbackPath.Length + 1).Split('&'))
                                {
                                    int equal = part.IndexOf('=');
                                    if (equal < 1) continue;
                                    string key = Uri.UnescapeDataString(part.Substring(0, equal));
                                    if (parameters.ContainsKey(key)) { valid = false; break; }
                                    parameters.Add(key, Uri.UnescapeDataString(part.Substring(equal + 1).Replace('+', ' ')));
                                }
                                string returned;
                                valid = valid && parameters.TryGetValue("state", out returned) && returned == state;
                            }
                            if (valid)
                            {
                                transferred = true;
                                return new BrowserCallback(client, parameters);
                            }
                            SendPage(client, "Invalid sign-in callback", "Return to the browser tab opened by Bypass Software.", false);
                        }
                        catch (IOException) { }
                        catch (ObjectDisposedException) { cancellation.ThrowIfCancellationRequested(); throw; }
                        finally { if (!transferred) client.Close(); }
                    }
                }
            }
        }

        private static void SendPage(TcpClient client, string title, string detail, bool success)
        {
            const string script = "history.replaceState(null,'','/auth/complete');";
            string hash;
            using (var sha = SHA256.Create()) hash = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(script)));
            string label = WebUtility.HtmlEncode(title);
            string html = "<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                "<title>" + label + "</title><style>body{background:#191919;color:#f2f2f2;font:16px/1.5 system-ui;margin:12vh auto;max-width:32rem;padding:20px}main{background:#242424;border:1px solid #444;border-radius:16px;padding:24px}h1{font-size:25px;margin:0}p:last-child{color:#b7b7b7;margin-bottom:0}</style>" +
                "<main><h1>" + label + "</h1><p>" + WebUtility.HtmlEncode(detail) + "</p><p>You can close this tab.</p></main><script>" + script + "</script></html>";
            byte[] body = Encoding.UTF8.GetBytes(html);
            byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + (success ? "200 OK" : "400 Bad Request") +
                "\r\nConnection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nContent-Type: text/html; charset=utf-8\r\n" +
                "Content-Security-Policy: default-src 'none'; script-src 'sha256-" + hash + "'; style-src 'unsafe-inline'; frame-ancestors 'none'\r\n" +
                "Content-Length: " + body.Length + "\r\n\r\n");
            try
            {
                NetworkStream stream = client.GetStream();
                stream.Write(header, 0, header.Length);
                stream.Write(body, 0, body.Length);
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (InvalidOperationException) { }
        }

        private sealed class BrowserCallback : IDisposable
        {
            private readonly TcpClient client;
            public readonly Dictionary<string, string> Fields;
            public BrowserCallback(TcpClient client, Dictionary<string, string> fields) { this.client = client; Fields = fields; }
            public void Complete(string title, string detail, bool success) { SendPage(client, title, detail, success); }
            public void Dispose() { client.Close(); }
        }

        private sealed class Discovery
        {
            public readonly Uri Authorize, Token, Keys;
            public Discovery(Uri authorize, Uri token, Uri keys) { Authorize = authorize; Token = token; Keys = keys; }
        }

        private async Task<string> GetAccessToken(CancellationToken cancellation, string rejectedToken = null)
        {
            string clientId = ActiveClientId;
            using (await LockSettings(cancellation))
            {
                var saved = ReadSettings();
                var profile = saved.Profiles.FirstOrDefault(item => item.ClientId == clientId);
                if (profile == null || !profile.CanUsePlan)
                {
                    settings = saved;
                    settings.ActiveClientId = clientId;
                    throw new ReconnectRequired();
                }
                if (profile.ExpiresUtc > DateTime.UtcNow.AddMinutes(1) && profile.AccessToken != rejectedToken) return profile.AccessToken;
                try
                {
                    var token = await Exchange(new Dictionary<string, string>
                    {
                        { "grant_type", "refresh_token" }, { "client_id", profile.ClientId },
                        { "refresh_token", profile.RefreshToken }, { "resource", Resource }
                    }, cancellation);
                    var refreshed = SaveTokens(saved, profile, token, true);
                    settings.ActiveClientId = clientId;
                    if (!refreshed.CanUsePlan) throw new ReconnectRequired();
                    return refreshed.AccessToken;
                }
                catch (TokenExchangeFailure failure)
                {
                    switch (failure.Code)
                    {
                        case "invalid_grant": case "invalid_refresh_token": case "token_expired": case "refresh_token_expired":
                        case "refresh_token_invalidated": case "refresh_token_reused":
                            ClearTokens(saved, profile);
                            settings.ActiveClientId = clientId;
                            throw new ReconnectRequired();
                        default: throw;
                    }
                }
            }
        }

        public async Task<Model[]> GetModels(CancellationToken cancellation)
        {
            string token = await GetAccessToken(cancellation);
            for (int attempt = 0; ; attempt++)
            {
                using (var request = ApiRequest(HttpMethod.Get, "/models", token))
                using (var response = await Http.SendAsync(request, cancellation))
                {
                    if (response.StatusCode != HttpStatusCode.Unauthorized || attempt != 0)
                    {
                        EnsureAccess(response);
                        return ParseModels(await response.Content.ReadAsStringAsync());
                    }
                }
                token = await GetAccessToken(cancellation, token);
            }
        }

        private static Model[] ParseModels(string json)
        {
            var catalog = Json(json);
            object list;
            if (!catalog.TryGetValue("models", out list) || !(list is IList))
                throw new InvalidOperationException("OpenAI did not return a model catalog for this account.");
            return ((IList)list).OfType<Dictionary<string, object>>()
                .Where(model => Value(model, "visibility") == "list" && Value(model, "slug").Length > 0)
                .Select(model => new Model(Value(model, "slug"), Value(model, "display_name"), false, AcceptsImages(model)))
                .GroupBy(model => model.Slug, StringComparer.Ordinal).Select(group => group.First()).ToArray();
        }

        private static bool AcceptsImages(Dictionary<string, object> model)
        {
            object modalities;
            return !model.TryGetValue("input_modalities", out modalities) || !(modalities is IList) ||
                ((IList)modalities).OfType<string>().Contains("image");
        }

        public async Task<string> SendChat(string model, string instructions, ChatMessage[] conversation,
            Action<string> progress, CancellationToken cancellation)
        {
            string token = await GetAccessToken(cancellation);
            var payload = new
            {
                model = model, instructions = ChatMessage.ImageGuidance + (String.IsNullOrWhiteSpace(instructions) ? "" : "\n\n" + instructions),
                store = false, stream = true, input = conversation.Select(message => message.ResponseItem()).ToArray()
            };
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var request = ApiRequest(HttpMethod.Post, "/responses", token))
            {
                request.Content = new StringContent(new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }.Serialize(payload), Encoding.UTF8, "application/json");
                using (var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token))
                {
                    EnsureAccess(response);
                    using (var stream = await response.Content.ReadAsStreamAsync())
                    using (deadline.Token.Register(stream.Dispose))
                    using (var reader = new StreamReader(stream))
                    {
                        try { return await ReadAnswer(reader, deadline.Token, progress); }
                        catch (IOException) { deadline.Token.ThrowIfCancellationRequested(); throw; }
                        catch (ObjectDisposedException) { deadline.Token.ThrowIfCancellationRequested(); throw; }
                    }
                }
            }
        }

        internal static async Task<string> ReadAnswer(TextReader reader, CancellationToken cancellation, Action<string> progress = null)
        {
            var answer = new StringBuilder();
            string line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                string data = line.Substring(5).Trim();
                if (data == "[DONE]") break;
                var entry = Json(data);
                string type = Value(entry, "type");
                if (type == "response.output_text.delta" || type == "response.refusal.delta")
                {
                    string delta = Value(entry, "delta");
                    answer.Append(delta);
                    if (progress != null) progress(delta);
                }
                if (type == "response.completed" && answer.Length > 0) return answer.ToString();
                if (type == "error" || type == "response.failed" || type == "response.incomplete")
                    throw new InvalidOperationException("ChatGPT could not complete the request. Check usage or try another model.");
            }
            throw new InvalidOperationException("The ChatGPT reply ended before a complete answer arrived.");
        }

        private static HttpRequestMessage ApiRequest(HttpMethod method, string path, string token)
        {
            var request = new HttpRequestMessage(method, Resource + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return request;
        }

        private static void EnsureAccess(HttpResponseMessage response)
        {
            if (response.IsSuccessStatusCode) return;
            int status = (int)response.StatusCode;
            if (status == 401) throw new ReconnectRequired();
            if (status == 403) throw new InvalidOperationException("ChatGPT plan access is unavailable for this account or workspace. Check Manage usage or switch accounts.");
            if (status == 429) throw new InvalidOperationException("ChatGPT usage is limited right now. Check Manage usage.");
            if (status == 400) throw new InvalidOperationException("ChatGPT rejected the request. Check the model and attachments.");
            throw new InvalidOperationException("ChatGPT returned HTTP " + status + ". Try again shortly.");
        }

        private static async Task<Dictionary<string, object>> Exchange(Dictionary<string, string> fields, CancellationToken cancellation, Uri tokenEndpoint = null)
        {
            using (var form = new FormUrlEncodedContent(fields))
            using (var response = await Http.PostAsync(tokenEndpoint ?? new Uri(Issuer + "/api/accounts/oauth/token"), form, cancellation))
            {
                string body = await response.Content.ReadAsStringAsync();
                if (response.IsSuccessStatusCode) return Json(body);
                string code = "";
                try { code = Value(Json(body), "error"); }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                throw new TokenExchangeFailure(code, (int)response.StatusCode);
            }
        }

        private Profile SaveTokens(Settings saved, Profile profile, Dictionary<string, object> token, bool refreshing)
        {
            string access = Value(token, "access_token");
            string refresh = Value(token, "refresh_token");
            string scope = Value(token, "scope");
            if (refreshing && scope.Length == 0) scope = profile.Scope;
            bool granted = HasPlanScope(scope);
            int seconds = 0;
            if (granted && (access.Length == 0 || (refresh.Length == 0 && !refreshing) ||
                !String.Equals(Value(token, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase) ||
                !Int32.TryParse(Value(token, "expires_in"), NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds < 1))
                throw new InvalidOperationException("OpenAI returned an incomplete connection.");
            var next = new Profile {
                ClientId = profile.ClientId, Subject = profile.Subject, Email = profile.Email, IdToken = profile.IdToken,
                AccessToken = granted ? access : null, RefreshToken = granted ? (refresh.Length > 0 ? refresh : profile.RefreshToken) : null,
                Scope = scope, ExpiresUtc = DateTime.UtcNow.AddSeconds(seconds)
            };
            int index = Array.FindIndex(saved.Profiles, item => item.ClientId == profile.ClientId);
            if (index < 0) saved.Profiles = saved.Profiles.Concat(new[] { next }).ToArray();
            else
            {
                string savedSubject = saved.Profiles[index].Subject;
                if (!String.IsNullOrEmpty(savedSubject) && savedSubject != next.Subject)
                    throw new InvalidOperationException("The ChatGPT registration belongs to a different account.");
                saved.Profiles[index] = next;
            }
            if (!refreshing) saved.ActiveClientId = next.ClientId;
            Save(saved);
            return next;
        }

        private static bool HasPlanScope(string scope) { return scope != null && scope.Split(' ').Contains(PlanScope); }

        private void Save(Settings next)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
            string temporary = settingsPath + "." + Guid.NewGuid().ToString("N");
            byte[] data = new UTF8Encoding(false).GetBytes(new JavaScriptSerializer().Serialize(next));
            try
            {
                File.WriteAllBytes(temporary, AppPaths.IsPortable ? data : ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
                if (File.Exists(settingsPath)) File.Replace(temporary, settingsPath, null);
                else File.Move(temporary, settingsPath);
                settings = next;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static async Task<Dictionary<string, object>> VerifyIdentity(string token, string clientId, string nonce, Uri keysEndpoint, CancellationToken cancellation)
        {
            string[] parts = token.Split('.');
            if (parts.Length != 3) throw new InvalidOperationException("OpenAI did not return a valid identity token.");
            var header = Json(Encoding.UTF8.GetString(FromBase64Url(parts[0])));
            var claims = Json(Encoding.UTF8.GetString(FromBase64Url(parts[1])));
            string keyId = Value(header, "kid");
            if (Value(header, "alg") != "RS256" || keyId.Length == 0) throw new InvalidOperationException("Unsupported identity token signature.");
            Dictionary<string, object> key;
            using (var response = await Http.GetAsync(keysEndpoint, cancellation))
            {
                CheckSignInResponse(response, "load OpenAI’s account verification keys");
                key = Objects(Json(await response.Content.ReadAsStringAsync()), "keys")
                    .FirstOrDefault(candidate => Value(candidate, "kid") == keyId && Value(candidate, "kty") == "RSA");
            }
            bool valid = false;
            if (key != null)
            {
                using (var rsa = new RSACng())
                {
                    rsa.ImportParameters(new RSAParameters { Modulus = FromBase64Url(Value(key, "n")), Exponent = FromBase64Url(Value(key, "e")) });
                    valid = rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), FromBase64Url(parts[2]),
                        HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
            }
            object audience;
            claims.TryGetValue("aud", out audience);
            var audiences = audience as IList;
            bool audienceMatches = (audience as string) == clientId || (audiences != null && audiences.OfType<string>().Contains(clientId));
            bool partyMatches = claims.ContainsKey("azp") || (audiences != null && audiences.Count > 1)
                ? Value(claims, "azp") == clientId : true;
            long expires, issued;
            double now = (DateTime.UtcNow - Epoch).TotalSeconds;
            if (!valid || Value(claims, "iss") != Issuer || !audienceMatches || !partyMatches || Value(claims, "nonce") != nonce || Value(claims, "sub").Length == 0 ||
                !Int64.TryParse(Value(claims, "exp"), out expires) || expires + 5 < now ||
                !Int64.TryParse(Value(claims, "iat"), out issued) || issued - 5 > now)
                throw new InvalidOperationException("Bypass Software could not verify the ChatGPT account identity.");
            return claims;
        }

        private static Dictionary<string, object> Json(string value)
        {
            return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(value);
        }

        private static string Value(Dictionary<string, object> data, string field)
        {
            object value;
            return data.TryGetValue(field, out value) ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "" : "";
        }

        private static IEnumerable<Dictionary<string, object>> Objects(Dictionary<string, object> data, string field)
        {
            object value;
            return data.TryGetValue(field, out value) && value is IList
                ? ((IList)value).OfType<Dictionary<string, object>>() : Enumerable.Empty<Dictionary<string, object>>();
        }

        private static string RandomValue()
        {
            byte[] bytes = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        private static string Base64Url(byte[] bytes) { return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
        private static byte[] FromBase64Url(string value)
        {
            value = value.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(value.PadRight((value.Length + 3) / 4 * 4, '='));
        }

        public sealed class Settings
        {
            public Settings() { Profiles = new Profile[0]; }
            public string HostId { get; set; }
            public Profile Profile { get; set; }
            public Profile[] Profiles { get; set; }
            public string ActiveClientId { get; set; }
        }
        public sealed class Profile
        {
            public string ClientId { get; set; }
            public string Subject { get; set; }
            public string Email { get; set; }
            public string IdToken { get; set; }
            public string AccessToken { get; set; }
            public string RefreshToken { get; set; }
            public string Scope { get; set; }
            public DateTime ExpiresUtc { get; set; }
            [ScriptIgnore]
            public bool SignedIn { get { return !String.IsNullOrEmpty(IdToken) || !String.IsNullOrEmpty(AccessToken); } }
            [ScriptIgnore]
            public bool CanUsePlan { get { return !String.IsNullOrEmpty(AccessToken) && !String.IsNullOrEmpty(RefreshToken) && HasPlanScope(Scope); } }
        }

        internal sealed class ReconnectRequired : InvalidOperationException
        {
            public ReconnectRequired() : base("Sign in again to use your ChatGPT plan.") { }
        }

        private sealed class TokenExchangeFailure : InvalidOperationException
        {
            public readonly string Code;
            public TokenExchangeFailure(string code, int status) : base(Describe(code, status)) { Code = code; }

            private static string Describe(string code, int status)
            {
                if (code == WorkspaceDenied) return WorkspaceHelp;
                if (code == "invalid_grant") return "OpenAI rejected the sign-in code. Retry with the same account, or use Add account for another workspace.";
                if (code == "invalid_client") return "OpenAI rejected the Bypass Software account registration. Try signing in with Add account.";
                if (code == "access_denied") return "OpenAI declined this sign-in. Check the selected account and try again.";
                return "OpenAI could not authorize this connection (HTTP " + status + "). Try again from Bypass Software.";
            }
        }

        public sealed class Model
        {
            public readonly string Slug;
            public readonly bool IsDefault;
            public readonly bool SupportsImages;
            private readonly string label;
            public Model(string slug, string display, bool isDefault = false, bool supportsImages = true)
            { Slug = slug; label = display.Length == 0 ? slug : display; IsDefault = isDefault; SupportsImages = supportsImages; }
            public override string ToString() { return SupportsImages ? label : label + " (text only)"; }
        }
    }
}
