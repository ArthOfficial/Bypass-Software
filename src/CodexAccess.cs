using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BypassSoftware
{
    internal sealed class CodexAccess
    {
        private readonly string home;
        private readonly Func<string> executable;
        private readonly Action<string> openBrowser;

        public CodexAccess(string profileId = "") : this(
            Path.Combine(AppPaths.IsPortable ? ChatPreferences.DataDirectory : AppPaths.LocalProfileDirectory,
                profileId.Length == 0 ? "codex" : Path.Combine("codex-profiles", profileId)),
            FindExecutable, url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { }

        internal CodexAccess(string home, Func<string> executable, Action<string> openBrowser)
        {
            this.home = home;
            this.executable = executable;
            this.openBrowser = openBrowser;
        }

        public async Task<Account> ReadAccount(CancellationToken token)
        {
            using (var rpc = await Open(token)) return await ReadAccount(rpc, token);
        }

        private static async Task<Account> ReadAccount(Connection rpc, CancellationToken token)
        {
            var result = await rpc.Call("account/read", new { refreshToken = false }, token);
            var account = Object(result, "account");
            return Text(account, "type") == "chatgpt" ? new Account(Text(account, "email"), Text(account, "planType")) : null;
        }

        public async Task<Account> SignIn(Action ready, CancellationToken token)
        {
            using (var rpc = await Open(token))
            {
                var start = await rpc.Call("account/login/start", new { type = "chatgpt" }, token);
                string loginId = Text(start, "loginId");
                Uri address;
                if (loginId.Length == 0 || !Uri.TryCreate(Text(start, "authUrl"), UriKind.Absolute, out address) ||
                    address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.UserInfo.Length != 0 ||
                    (address.Host != "auth.openai.com" && address.Host != "chatgpt.com"))
                    throw new InvalidOperationException("Codex returned an unexpected sign-in destination.");
                openBrowser(address.AbsoluteUri);
                ready();
                while (true)
                {
                    var message = await rpc.ReadEvent(token);
                    var fields = Object(message, "params");
                    if (Text(message, "method") != "account/login/completed" || loginId != Text(fields, "loginId")) continue;
                    if (!Flag(fields, "success"))
                        throw new InvalidOperationException("Codex sign-in could not finish. Check the message in your browser.");
                    var account = await ReadAccount(rpc, token);
                    if (account == null) throw new InvalidOperationException("Codex did not confirm a ChatGPT account.");
                    return account;
                }
            }
        }

        public async Task SignOut(CancellationToken token)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(20));
                using (var rpc = await Open(deadline.Token)) await rpc.Call("account/logout", null, deadline.Token);
            }
        }

        public async Task<Catalog> GetCatalog(CancellationToken token)
        {
            using (var rpc = await Open(token))
            {
                var account = await ReadAccount(rpc, token);
                if (account == null) throw new ChatGptPlan.ReconnectRequired();
                var models = new List<ChatGptPlan.Model>();
                var seenModels = new HashSet<string>(StringComparer.Ordinal);
                var seenCursors = new HashSet<string>(StringComparer.Ordinal);
                string cursor = null;
                do
                {
                    var page = await rpc.Call("model/list", new { cursor, includeHidden = false, limit = 100 }, token);
                    var entries = Field(page, "data") as IList;
                    if (entries == null) throw new InvalidOperationException("Codex did not return a model list.");
                    foreach (var model in entries.OfType<Dictionary<string, object>>())
                    {
                        string slug = Text(model, "model");
                        var modalities = Field(model, "inputModalities") as IList;
                        if (slug.Length == 0 || Flag(model, "hidden") || !seenModels.Add(slug)) continue;
                        bool supportsImages = modalities == null || modalities.OfType<string>().Contains("image");
                        models.Add(new ChatGptPlan.Model(slug, Text(model, "displayName"), Flag(model, "isDefault"), supportsImages));
                    }
                    cursor = Text(page, "nextCursor");
                } while (cursor.Length > 0 && seenCursors.Add(cursor));

                return new Catalog(account, models.ToArray(), await ReadUsage(rpc, token));
            }
        }

        private static async Task<UsageSnapshot> ReadUsage(Connection rpc, CancellationToken token)
        {
            Dictionary<string, object> result = null;
            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(6));
                    result = await rpc.Call("account/rateLimits/read", null, deadline.Token);
                }
            }
            catch (InvalidOperationException) { }
            catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
            var legacy = Object(result, "rateLimits");
            var limits = Object(Object(result, "rateLimitsByLimitId"), "codex") ?? legacy;
            int? remaining = FiveHourRemaining(limits);
            if (!remaining.HasValue && Text(legacy, "limitId") != "" && Text(legacy, "limitId") != "codex")
                legacy = null;
            int available;
            int? resets = Int32.TryParse(Text(Object(result, "rateLimitResetCredits"), "availableCount"), out available)
                ? Math.Max(0, available) : (int?)null;
            return new UsageSnapshot(FormatUsage(limits), remaining ?? FiveHourRemaining(legacy), resets);
        }

        public async Task<UsageSnapshot> GetUsage(string expectedEmail, CancellationToken token)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                using (var rpc = await Open(deadline.Token))
                {
                    var account = await ReadAccount(rpc, deadline.Token);
                    if (account == null || !String.Equals(account.Email, expectedEmail, StringComparison.OrdinalIgnoreCase))
                        throw new ChatGptPlan.ReconnectRequired();
                    return await ReadUsage(rpc, deadline.Token);
                }
            }
        }

        public async Task<Tuple<string, UsageSnapshot>> RedeemReset(string expectedEmail, string attemptKey, CancellationToken token)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                using (var rpc = await Open(deadline.Token))
                {
                    var account = await ReadAccount(rpc, deadline.Token);
                    if (account == null || String.IsNullOrEmpty(expectedEmail) ||
                        !String.Equals(account.Email, expectedEmail, StringComparison.OrdinalIgnoreCase))
                        throw new ChatGptPlan.ReconnectRequired();
                    var response = await rpc.Call("account/rateLimitResetCredit/consume",
                        new { idempotencyKey = attemptKey }, deadline.Token);
                    return Tuple.Create(Text(response, "outcome"), await ReadUsage(rpc, deadline.Token));
                }
            }
        }

        private static int? FiveHourRemaining(Dictionary<string, object> limits)
        {
            foreach (var window in new[] { Object(limits, "primary"), Object(limits, "secondary") })
            {
                int minutes, used;
                if (Int32.TryParse(Text(window, "windowDurationMins"), out minutes) && minutes == 300 &&
                    Int32.TryParse(Text(window, "usedPercent"), out used))
                    return 100 - Math.Max(0, Math.Min(100, used));
            }
            return null;
        }

        private static string FormatUsage(Dictionary<string, object> limits)
        {
            var summaries = new List<string>();
            foreach (var window in new[] { Object(limits, "primary"), Object(limits, "secondary") })
            {
                double used;
                if (!Double.TryParse(Text(window, "usedPercent"), NumberStyles.Float, CultureInfo.InvariantCulture, out used) ||
                    Double.IsNaN(used) || Double.IsInfinity(used)) continue;
                int minutes;
                string label = Int32.TryParse(Text(window, "windowDurationMins"), out minutes) && minutes > 0
                    ? (minutes % 1440 == 0 ? (minutes / 1440) + "d" : minutes % 60 == 0 ? (minutes / 60) + "h" : minutes + "m") + " "
                    : "";
                summaries.Add(label + Math.Max(0, Math.Min(100, 100 - used)).ToString("0.#", CultureInfo.CurrentCulture) + "% left");
            }
            return summaries.Count == 0 ? "Usage unavailable. Check Manage usage." : "Codex usage  ·  " + String.Join("   ·   ", summaries);
        }

        public async Task<string> SendChat(string model, string instructions, ChatMessage[] conversation,
            Action<string> progress, Action<int> updateFiveHour, CancellationToken token)
        {
            using (var rpc = await Open(token))
            {
                if (await ReadAccount(rpc, token) == null) throw new ChatGptPlan.ReconnectRequired();
                var started = await rpc.Call("thread/start", new
                {
                    model, cwd = home, ephemeral = true, approvalPolicy = "never", sandbox = "read-only",
                    baseInstructions = "You are a general-purpose chat assistant. " + ChatMessage.ImageGuidance + " Do not use tools.",
                    developerInstructions = String.IsNullOrWhiteSpace(instructions) ? null : instructions
                }, token);
                string threadId = Text(Object(started, "thread"), "id");
                if (threadId.Length == 0) throw new InvalidOperationException("Codex did not start the chat.");
                if (conversation.Length > 1)
                {
                    await rpc.Call("thread/inject_items", new
                    {
                        threadId, items = conversation.Take(conversation.Length - 1).Select(message => message.ResponseItem()).ToArray()
                    }, token);
                }
                var turn = await rpc.Call("turn/start", new { threadId, input = conversation[conversation.Length - 1].CodexInput() }, token);
                string turnId = Text(Object(turn, "turn"), "id");
                if (turnId.Length == 0) throw new InvalidOperationException("Codex did not accept the message.");
                var answer = new StringBuilder();
                string final = "";
                while (true)
                {
                    var message = await rpc.ReadEvent(token);
                    string method = Text(message, "method");
                    var fields = Object(message, "params");
                    if (method == "account/rateLimits/updated")
                    {
                        var remaining = FiveHourRemaining(Object(fields, "rateLimits"));
                        if (remaining.HasValue) updateFiveHour(remaining.Value);
                        continue;
                    }
                    if (Text(fields, "threadId") != threadId) continue;
                    if (method == "item/agentMessage/delta" && Text(fields, "turnId") == turnId)
                    {
                        string delta = Text(fields, "delta");
                        answer.Append(delta);
                        if (progress != null) progress(delta);
                    }
                    if (method == "item/completed" && Text(fields, "turnId") == turnId)
                    {
                        var item = Object(fields, "item");
                        if (Text(item, "type") == "agentMessage") final = Text(item, "text");
                    }
                    if (method != "turn/completed") continue;
                    var completed = Object(fields, "turn");
                    if (Text(completed, "id") != turnId) continue;
                    string reply = (final.Length > 0 ? final : answer.ToString()).Trim();
                    if (Text(completed, "status") == "completed" && reply.Length > 0) return reply;
                    throw new InvalidOperationException("Codex could not complete this message. Check the selected model and Manage usage.");
                }
            }
        }

        private async Task<Connection> Open(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string path = executable();
            if (path == null)
                throw new InvalidOperationException("Codex is required for this sign-in. Install the Codex CLI on PATH or choose Direct plan access.");
            Directory.CreateDirectory(home);
            var start = new ProcessStartInfo(path)
            {
                Arguments = "app-server --listen stdio:// -c cli_auth_credentials_store=file -c forced_login_method=chatgpt " +
                    "-c features.shell_tool=false -c features.shell_snapshot=false -c features.view_image=false " +
                    "-c features.multi_agent=false -c features.apps=false -c web_search=disabled -c mcp_servers={}",
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = home,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            start.EnvironmentVariables["CODEX_HOME"] = home;
            foreach (string key in new[] { "OPENAI_API_KEY", "CODEX_API_KEY", "OPENAI_BASE_URL" })
                start.EnvironmentVariables.Remove(key);
            Connection rpc;
            try { rpc = new Connection(start); }
            catch (System.ComponentModel.Win32Exception)
            {
                throw new InvalidOperationException("Bypass Software could not start the installed Codex runtime. Check that codex.exe opens on this PC.");
            }
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    await rpc.Call("initialize", new
                    {
                        clientInfo = new { name = "bypass-software", title = "Bypass Software", version = typeof(CodexAccess).Assembly.GetName().Version.ToString() }
                    }, timeout.Token);
                    await rpc.Notify("initialized", token);
                }
                return rpc;
            }
            catch { rpc.Dispose(); throw; }
        }

        internal static string FindExecutable()
        {
            foreach (string bundled in new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "codex.exe"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "codex", "codex.exe"),
                Path.Combine(AppPaths.PortableDirectory, "codex.exe"),
                Path.Combine(AppPaths.PortableDirectory, "codex", "codex.exe"),
                Path.Combine(AppPaths.PortableDirectory, "codex-runtime", "codex.exe")
            })
            {
                if (File.Exists(bundled)) return bundled;
            }
            foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                string folder = directory.Trim().Trim('"');
                if (folder.Length == 0 || !Path.IsPathRooted(folder)) continue;
                string candidate = Path.Combine(folder, "codex.exe");
                if (File.Exists(candidate)) return candidate;
            }
            const string family = "OpenAI.Codex_2p2nqsd0c76g0";
            uint count = 0, chars = 0;
            if (GetPackagesByPackageFamily(family, ref count, null, ref chars, null) != 122 || count == 0) return null;
            var names = new char[chars];
            if (GetPackagesByPackageFamily(family, ref count, new IntPtr[count], ref chars, names) != 0) return null;
            foreach (string package in new string(names).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                uint length = 0;
                if (GetPackagePathByFullName(package, ref length, null) != 122) continue;
                var path = new StringBuilder((int)length);
                if (GetPackagePathByFullName(package, ref length, path) != 0) continue;
                string candidate = Path.Combine(path.ToString(), "app", "resources", "codex.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetPackagesByPackageFamily(string family, ref uint count, [Out] IntPtr[] names, ref uint length, [Out] char[] buffer);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetPackagePathByFullName(string name, ref uint length, StringBuilder path);

        private static object Field(Dictionary<string, object> fields, string key)
        {
            object value;
            return fields != null && fields.TryGetValue(key, out value) ? value : null;
        }
        private static Dictionary<string, object> Object(Dictionary<string, object> fields, string key)
        { return Field(fields, key) as Dictionary<string, object>; }
        private static string Text(Dictionary<string, object> fields, string key)
        { return Convert.ToString(Field(fields, key), CultureInfo.InvariantCulture) ?? ""; }
        private static bool Flag(Dictionary<string, object> fields, string key)
        { return (Field(fields, key) as bool?) == true; }

        internal sealed class Account
        {
            public readonly string Email;
            public readonly string Plan;
            public Account(string email, string plan) { Email = email; Plan = plan; }
        }

        internal sealed class Catalog
        {
            public readonly Account Account;
            public readonly ChatGptPlan.Model[] Models;
            public readonly UsageSnapshot Usage;
            public Catalog(Account account, ChatGptPlan.Model[] models, UsageSnapshot usage)
            { Account = account; Models = models; Usage = usage; }
        }

        internal sealed class UsageSnapshot
        {
            public readonly string Summary;
            public readonly int? FiveHourRemaining;
            public readonly int? AvailableResets;

            public UsageSnapshot(string summary, int? fiveHourRemaining, int? availableResets)
            { Summary = summary; FiveHourRemaining = fiveHourRemaining; AvailableResets = availableResets; }
        }

        private sealed class Connection : IDisposable
        {
            private readonly Process process;
            private readonly StreamWriter input;
            private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
            private readonly Queue<Dictionary<string, object>> events = new Queue<Dictionary<string, object>>();
            private int lastId;

            public Connection(ProcessStartInfo start)
            {
                process = Process.Start(start);
                process.ErrorDataReceived += delegate { };
                process.BeginErrorReadLine();
                input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            }

            public async Task<Dictionary<string, object>> Call(string method, object fields, CancellationToken token)
            {
                int id = ++lastId;
                var request = new Dictionary<string, object> { { "id", id }, { "method", method } };
                if (fields != null) request.Add("params", fields);
                await Write(request, token);
                while (true)
                {
                    var message = await Read(token);
                    if (Text(message, "id") == id.ToString(CultureInfo.InvariantCulture))
                    {
                        if (message.ContainsKey("error")) throw new InvalidOperationException("Codex rejected " + method + ".");
                        return Object(message, "result") ?? new Dictionary<string, object>();
                    }
                    if (message.ContainsKey("method")) events.Enqueue(message);
                }
            }

            public Task Notify(string method, CancellationToken token) { return Write(new { method }, token); }

            public Task<Dictionary<string, object>> ReadEvent(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                return events.Count == 0 ? Read(token) : Task.FromResult(events.Dequeue());
            }

            private async Task Write(object value, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                using (token.Register(Stop))
                {
                    try { await input.WriteLineAsync(json.Serialize(value)); }
                    catch (IOException) { token.ThrowIfCancellationRequested(); throw; }
                }
            }

            private async Task<Dictionary<string, object>> Read(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                using (token.Register(Stop))
                while (true)
                {
                    string line;
                    try { line = await process.StandardOutput.ReadLineAsync(); }
                    catch (IOException) { token.ThrowIfCancellationRequested(); throw; }
                    token.ThrowIfCancellationRequested();
                    if (line == null) throw new InvalidOperationException("Codex closed before it could reply. Check your Codex installation.");
                    var message = json.Deserialize<Dictionary<string, object>>(line);
                    if (message.ContainsKey("method") && Field(message, "id") != null)
                    {
                        await Write(new { id = message["id"], error = new { code = -32601, message = "Bypass Software does not accept tool requests." } }, token);
                        continue;
                    }
                    return message;
                }
            }

            private void Stop()
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }

            public void Dispose()
            {
                Stop();
                try { input.Dispose(); }
                catch (IOException) { }
                process.Dispose();
            }
        }
    }
}
