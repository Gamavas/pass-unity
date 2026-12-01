using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Gamavas.Pass.Core
{
    /// <summary>
    /// Catches the sign-in's return on this computer (RFC 8252 loopback redirect): listens on
    /// 127.0.0.1 at a free port, which Gamavas accepts for an app that registered http://127.0.0.1/.
    /// Only this machine can reach it.
    /// </summary>
    public sealed class LoopbackReceiver : IRedirectReceiver
    {
        readonly HttpListener _listener = new HttpListener();
        public string RedirectUri { get; }
        /// <summary>The listener lives in this process: a restarted game can't finish the sign-in.</summary>
        public bool SurvivesRestart => false;

        public LoopbackReceiver(string path = "/")
        {
            var port = FreePort();
            if (!path.StartsWith("/")) path = "/" + path;
            if (!path.EndsWith("/")) path += "/";
            RedirectUri = "http://127.0.0.1:" + port + path;
            _listener.Prefixes.Add(RedirectUri);
            _listener.Start();
        }

        static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        /// <summary>
        /// Waits for the browser to come back with this sign-in's `state`, and returns the code.
        /// Requests with another state (or none) get an error page and are ignored.
        /// </summary>
        public async Task<string> WaitForCodeAsync(string state, TimeSpan timeout, CancellationToken cancel = default)
        {
            using (var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                timer.CancelAfter(timeout);
                using (timer.Token.Register(() => { try { _listener.Stop(); } catch (ObjectDisposedException) { } }))
                {
                    while (true)
                    {
                        HttpListenerContext context;
                        try
                        {
                            context = await _listener.GetContextAsync();
                        }
                        catch (Exception) when (timer.Token.IsCancellationRequested)
                        {
                            throw new GamavasPassException(cancel.IsCancellationRequested ? "cancelled" : "timeout", "The sign-in wasn't finished in time.");
                        }
                        var query = context.Request.QueryString;
                        if (query["state"] != state)
                        {
                            Respond(context, 400, "This sign-in link isn't for this game. Go back to the game and try again.");
                            continue;
                        }
                        var error = query["error"];
                        var code = query["code"];
                        Respond(context, 200, error == null
                            ? "You're signed in. You can close this window and go back to the game."
                            : "Sign-in was cancelled. You can close this window and go back to the game.");
                        if (error != null) throw new GamavasPassException(error, query["error_description"]);
                        if (string.IsNullOrEmpty(code)) throw new GamavasPassException("no_code");
                        return code;
                    }
                }
            }
        }

        static void Respond(HttpListenerContext context, int status, string message)
        {
            var html = "<!doctype html><meta charset=utf-8><meta name=viewport content=\"width=device-width,initial-scale=1\"><title>Gamavas</title>" +
                       "<body style=\"font:16px system-ui;background:#dfdff0;display:grid;place-items:center;min-height:100vh;margin:0\">" +
                       "<p style=\"max-width:360px;text-align:center\">" + WebUtility.HtmlEncode(message) + "</p>";
            var bytes = Encoding.UTF8.GetBytes(html);
            context.Response.StatusCode = status;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.OutputStream.Close();
        }

        public void Dispose()
        {
            try { _listener.Close(); } catch (ObjectDisposedException) { }
        }
    }
}
