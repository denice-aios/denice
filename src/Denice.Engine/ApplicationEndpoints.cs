// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine;

/// <summary>
/// The application session's attached WebSocket endpoints, read by every server attempt at request time. Thread-safe;
/// one endpoint per name. Detaching cancels the attachment's token, which closes every connection the endpoint holds.
/// </summary>
internal sealed class ApplicationEndpoints
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Attachment> _attached = new(StringComparer.Ordinal);

    /// <summary>Attaches an endpoint until the returned handle is disposed.</summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <returns>The handle; disposing it detaches the endpoint and closes its open connections.</returns>
    /// <exception cref="ArgumentException">The name is not lower-case letters only, the token is empty or the origins are missing.</exception>
    /// <exception cref="InvalidOperationException">An endpoint of the same name is attached.</exception>
    internal IDisposable Attach(IApplicationEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        string name = endpoint.Name;
        if (string.IsNullOrEmpty(name) || !name.All(char.IsAsciiLetterLower))
        {
            throw new ArgumentException("An application endpoint's name must be lower-case letters only.", nameof(endpoint));
        }

        if (string.IsNullOrEmpty(endpoint.Token) || endpoint.AllowedOrigins is null)
        {
            throw new ArgumentException("An application endpoint needs a token and its allowed origins.", nameof(endpoint));
        }

        var attachment = new Attachment(this, name, endpoint);
        lock (_gate)
        {
            if (!_attached.TryAdd(name, attachment))
            {
                attachment.Release();
                throw new InvalidOperationException($"An application endpoint named '{name}' is already attached.");
            }
        }

        return attachment;
    }

    /// <summary>Finds the endpoint attached under a name.</summary>
    /// <param name="name">The name from the request path.</param>
    /// <param name="endpoint">The endpoint, when attached.</param>
    /// <param name="detached">Cancelled when the endpoint is detached.</param>
    /// <returns>Whether an endpoint is attached under the name.</returns>
    internal bool TryFind(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IApplicationEndpoint? endpoint, out CancellationToken detached)
    {
        lock (_gate)
        {
            if (_attached.TryGetValue(name, out Attachment? attachment))
            {
                endpoint = attachment.Endpoint;
                detached = attachment.Detached;
                return true;
            }
        }

        endpoint = null;
        detached = CancellationToken.None;
        return false;
    }

    private void Detach(Attachment attachment)
    {
        lock (_gate)
        {
            if (_attached.TryGetValue(attachment.Name, out Attachment? current) && ReferenceEquals(current, attachment))
            {
                _ = _attached.Remove(attachment.Name);
            }
        }

        attachment.Release();
    }

    /// <summary>One attached endpoint and the handle that detaches it.</summary>
    private sealed class Attachment : IDisposable
    {
        private readonly ApplicationEndpoints _owner;
        private readonly CancellationTokenSource _detach = new();
        private int _disposed;

        internal Attachment(ApplicationEndpoints owner, string name, IApplicationEndpoint endpoint)
        {
            _owner = owner;
            Name = name;
            Endpoint = endpoint;
            Detached = _detach.Token;
        }

        internal string Name { get; }

        internal IApplicationEndpoint Endpoint { get; }

        internal CancellationToken Detached { get; }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.Detach(this);
            }
        }

        /// <summary>Cancels the attachment's connections and releases its token source.</summary>
        internal void Release()
        {
            _detach.Cancel();
            _detach.Dispose();
        }
    }
}
