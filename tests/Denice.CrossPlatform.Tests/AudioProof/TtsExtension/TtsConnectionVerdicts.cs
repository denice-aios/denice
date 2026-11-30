// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux page speech proof's connection verdicts, for the speech extension reaching DENICE's application server:
/// extensionConnected, originObserved, contentScriptRan, tokenFetchedSameOrigin, storageWritten and reconnectedAfterRestart,
/// with the hostPermissionNeeded finding. Each is judged from what was observed (the bridge's journal, the DevTools Network
/// events of the application page and of the extension's service worker, the worker's stored value); where DevTools could
/// not observe a step, the evidence says the verdict was inferred from the worker's connection and why.
/// </summary>
internal static class TtsConnectionVerdicts
{
    private const string TokenPath = "/platform/speech/token";

    /// <summary>Computes the verdicts.</summary>
    /// <param name="run">What the run observed.</param>
    /// <returns>An object with "verdicts", "reasons", "evidence" and "findings".</returns>
    internal static JsonObject Evaluate(Connection run)
    {
        ArgumentNullException.ThrowIfNull(run);
        JsonObject[] connects = [.. run.Journal.Where(entry => Is(entry?["path"], "log") && Is(entry?["body"]?["kind"], "connected")).Select(entry => (JsonObject)entry!["body"]!["details"]!.DeepClone())];
        string? current = run.SecondOrigin ?? run.FirstOrigin;
        bool connected = connects.Length > 0;
        bool reconnected = run.SecondOrigin is { } second && !string.Equals(second, run.FirstOrigin, StringComparison.Ordinal)
            && connects.Any(details => Is(details["origin"], second));
        JsonArray handshakes = Handshakes(run.WorkerEvents);
        JsonArray tokens = TokenRequests(run.PageEvents);
        bool originSeen = handshakes.Any(item => Is(item?["origin"], run.ExpectedOrigin) && Integer(item?["status"]) == 101);
        bool tokenSeen = tokens.Count > 0;
        bool tokenSameOrigin = tokenSeen && tokens.All(item => Is(item?["status"], 200) && Is(item?["sameOriginAsPage"], true) && item?["accessControlAllowOrigin"] is null
            && (item?["secFetchSite"] is null || Is(item?["secFetchSite"], "same-origin")));
        bool storageSeen = run.Storage is { } stored && Is(stored["origin"], current) && Integer(stored["tokenLength"]) > 0;
        var evidence = new JsonObject
        {
            ["expectedOrigin"] = run.ExpectedOrigin,
            ["applicationOrigins"] = new JsonArray(run.FirstOrigin, run.SecondOrigin),
            ["connects"] = new JsonArray([.. connects]),
            ["workerTarget"] = run.WorkerTarget,
            ["handshakes"] = handshakes,
            ["tokenRequests"] = tokens,
            ["storage"] = run.Storage?.DeepClone(),
            ["originObservedFrom"] = Source(originSeen, "the worker's WebSocket handshake (DevTools)", connected, "the server accepted the connection, so its Origin was exactly the expected one"),
            ["contentScriptFrom"] = Source(tokenSeen, "the application page's token request (DevTools)", connected, "the worker connected to the application origin, which only the content script stores"),
            ["storageFrom"] = Source(storageSeen, "chrome.storage.local read in the worker (DevTools)", connected, "the worker connects only from the stored value"),
        };
        var verdicts = new JsonObject
        {
            ["extensionConnected"] = connected,
            ["originObserved"] = originSeen || (handshakes.Count == 0 && connected),
            ["contentScriptRan"] = tokenSeen || connected,
            ["tokenFetchedSameOrigin"] = tokenSeen ? tokenSameOrigin : connected,
            ["storageWritten"] = storageSeen || (run.Storage is null && connected),
            ["reconnectedAfterRestart"] = reconnected,
        };
        var reasons = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> verdict in verdicts.Where(pair => !Is(pair.Value, true)))
        {
            reasons[verdict.Key] = verdict.Key switch
            {
                "extensionConnected" => "no 'connected' report from the worker reached the bridge; see handshakes and tokenRequests",
                "originObserved" => "no handshake from " + run.ExpectedOrigin + " was accepted; see handshakes for the Origin sent",
                "tokenFetchedSameOrigin" => "a token request was not a same-origin 200 without CORS headers; see tokenRequests",
                "storageWritten" => "the worker's stored value is not the application origin with a token; see storage",
                "reconnectedAfterRestart" => run.SecondOrigin is null ? "no server restart was observed" : "no 'connected' report for " + run.SecondOrigin,
                _ => "see evidence",
            };
        }

        var findings = new JsonObject
        {
            ["hostPermissionNeeded"] = $"not tested: the manifest grants host_permissions http://127.0.0.1/*, and with it the worker's WebSocket {(connected ? "connected" : "did not connect")}",
        };
        return new JsonObject { ["verdicts"] = verdicts, ["reasons"] = reasons, ["evidence"] = evidence, ["findings"] = findings };
    }

    /// <summary>Reads the worker's WebSocket handshakes from its DevTools Network events: the URL, the Origin sent and the status.</summary>
    /// <param name="events">The worker target's events, or null when it could not be attached.</param>
    /// <returns>One entry per WebSocket.</returns>
    internal static JsonArray Handshakes(IReadOnlyList<JsonNode>? events)
    {
        var sockets = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (JsonNode item in events ?? [])
        {
            string? method = item["method"]?.GetValue<string>();
            JsonNode? parameters = item["params"];
            if (parameters?["requestId"]?.GetValue<string>() is not { } id || method is null || !method.StartsWith("Network.webSocket", StringComparison.Ordinal))
            {
                continue;
            }

            if (!sockets.TryGetValue(id, out JsonObject? socket))
            {
                socket = new JsonObject { ["url"] = null, ["origin"] = null, ["status"] = null };
                sockets[id] = socket;
            }

            switch (method)
            {
                case "Network.webSocketCreated":
                    socket["url"] = parameters["url"]?.DeepClone();
                    break;
                case "Network.webSocketWillSendHandshakeRequest":
                    socket["origin"] ??= Header(parameters["request"]?["headers"], "Origin");
                    break;
                case "Network.webSocketHandshakeResponseReceived":
                    socket["status"] = parameters["response"]?["status"]?.DeepClone();
                    socket["origin"] ??= Header(parameters["response"]?["requestHeaders"], "Origin");
                    break;
                case "Network.webSocketClosed":
                    socket["closed"] = true;
                    break;
            }
        }

        return new JsonArray([.. sockets.Values]);
    }

    /// <summary>Reads the application page's token requests from its DevTools Network events.</summary>
    /// <param name="events">The page target's events.</param>
    /// <returns>One entry per token request: URL, page, status, Sec-Fetch-Site and any Access-Control-Allow-Origin.</returns>
    internal static JsonArray TokenRequests(IReadOnlyList<JsonNode> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var requests = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (JsonNode item in events)
        {
            string? method = item["method"]?.GetValue<string>();
            JsonNode? parameters = item["params"];
            if (parameters?["requestId"]?.GetValue<string>() is not { } id)
            {
                continue;
            }

            if (string.Equals(method, "Network.requestWillBeSent", StringComparison.Ordinal))
            {
                string? url = parameters["request"]?["url"]?.GetValue<string>();
                if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out Uri? address) || !string.Equals(address.AbsolutePath, TokenPath, StringComparison.Ordinal))
                {
                    continue;
                }

                string? page = parameters["documentURL"]?.GetValue<string>();
                bool same = page is not null && Uri.TryCreate(page, UriKind.Absolute, out Uri? document) && string.Equals(document.GetLeftPart(UriPartial.Authority), address.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal);
                requests[id] = new JsonObject { ["url"] = url, ["page"] = page, ["sameOriginAsPage"] = same, ["status"] = null, ["secFetchSite"] = Header(parameters["request"]?["headers"], "Sec-Fetch-Site"), ["accessControlAllowOrigin"] = null };
            }
            else if (requests.TryGetValue(id, out JsonObject? request))
            {
                switch (method)
                {
                    case "Network.requestWillBeSentExtraInfo":
                        request["secFetchSite"] = Header(parameters["headers"], "Sec-Fetch-Site") ?? request["secFetchSite"]?.DeepClone();
                        break;
                    case "Network.responseReceived":
                        request["status"] = parameters["response"]?["status"]?.DeepClone();
                        request["accessControlAllowOrigin"] = Header(parameters["response"]?["headers"], "Access-Control-Allow-Origin") ?? request["accessControlAllowOrigin"]?.DeepClone();
                        break;
                    case "Network.responseReceivedExtraInfo":
                        request["accessControlAllowOrigin"] = Header(parameters["headers"], "Access-Control-Allow-Origin") ?? request["accessControlAllowOrigin"]?.DeepClone();
                        break;
                }
            }
        }

        return new JsonArray([.. requests.Values]);
    }

    private static string? Source(bool observed, string how, bool connected, string inference)
    {
        if (observed)
        {
            return how;
        }

        return connected ? "inferred: " + inference : null;
    }

    private static JsonNode? Header(JsonNode? headers, string name) =>
        headers is JsonObject all ? all.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.DeepClone() : null;

    private static bool Is(JsonNode? node, string? expected) => node is JsonValue value && value.TryGetValue(out string? text) && string.Equals(text, expected, StringComparison.Ordinal);

    private static bool Is(JsonNode? node, int expected) => Integer(node) == expected;

    private static bool Is(JsonNode? node, bool expected) => node is JsonValue value && value.TryGetValue(out bool flag) && flag == expected;

    private static int? Integer(JsonNode? node) => node is JsonValue value && value.TryGetValue(out double number) ? (int)number : null;

    /// <summary>What the run observed about the extension's connection.</summary>
    internal sealed class Connection
    {
        /// <summary>Gets the bridge's journal.</summary>
        internal required JsonArray Journal { get; init; }

        /// <summary>Gets the Origin the speech endpoint allows.</summary>
        internal required string ExpectedOrigin { get; init; }

        /// <summary>Gets the first application page's origin, or null if the server never became ready.</summary>
        internal required string? FirstOrigin { get; init; }

        /// <summary>Gets the application page's origin after the forced restart, or null if none happened.</summary>
        internal required string? SecondOrigin { get; init; }

        /// <summary>Gets the application page's DevTools Network events.</summary>
        internal required IReadOnlyList<JsonNode> PageEvents { get; init; }

        /// <summary>Gets the worker's DevTools Network events, or null when its target could not be attached.</summary>
        internal required IReadOnlyList<JsonNode>? WorkerEvents { get; init; }

        /// <summary>Gets how the worker target was found, or why not.</summary>
        internal required string WorkerTarget { get; init; }

        /// <summary>Gets the worker's stored value read through DevTools ({origin, tokenLength}), or null when it could not be read.</summary>
        internal required JsonNode? Storage { get; init; }
    }
}
