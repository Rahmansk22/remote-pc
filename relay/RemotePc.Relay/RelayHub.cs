using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemotePc.Relay;

public sealed class RelayHub
{
    private sealed class AgentConnection
    {
        public required string ComputerId { get; init; }
        public required byte[] SecretHash { get; init; }
        public required WebSocket Socket { get; init; }
        public SemaphoreSlim SendLock { get; } = new(1, 1);
    }

    private sealed record PendingRequest(
        AgentConnection Agent,
        TaskCompletionSource<RelayEnvelope?> Tcs);

    private readonly ConcurrentDictionary<string, AgentConnection> _agents = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PendingRequest> _pending = new(StringComparer.Ordinal);
    private readonly object _registerGate = new();

    public bool TryRegisterAgent(string computerId, string relaySecret, WebSocket socket, out string? error)
    {
        if (string.IsNullOrWhiteSpace(computerId) || computerId.Length > 64 ||
            string.IsNullOrWhiteSpace(relaySecret) || relaySecret.Length < 16)
        {
            error = "Invalid computerId or relaySecret.";
            return false;
        }

        var secretHash = SHA256.HashData(Encoding.UTF8.GetBytes(relaySecret));
        AgentConnection? replaced = null;
        lock (_registerGate)
        {
            if (_agents.TryGetValue(computerId, out var existing))
            {
                if (!CryptographicOperations.FixedTimeEquals(existing.SecretHash, secretHash))
                {
                    error = "Computer ID is already claimed with a different secret.";
                    return false;
                }

                replaced = existing;
            }

            _agents[computerId] = new AgentConnection
            {
                ComputerId = computerId,
                SecretHash = secretHash,
                Socket = socket
            };
        }

        if (replaced is not null)
        {
            try
            {
                replaced.Socket.Abort();
            }
            catch
            {
            }

            FailPendingForAgent(replaced);
        }

        error = null;
        return true;
    }

    public void UnregisterAgent(string computerId, WebSocket socket)
    {
        AgentConnection? removed = null;
        lock (_registerGate)
        {
            if (_agents.TryGetValue(computerId, out var current) && ReferenceEquals(current.Socket, socket))
            {
                if (_agents.TryRemove(computerId, out var existing))
                {
                    removed = existing;
                }
            }
        }

        if (removed is not null)
        {
            FailPendingForAgent(removed);
        }
    }

    private void FailPendingForAgent(AgentConnection agent)
    {
        foreach (var kvp in _pending)
        {
            if (ReferenceEquals(kvp.Value.Agent, agent) && _pending.TryRemove(kvp.Key, out var pending))
            {
                pending.Tcs.TrySetResult(null);
            }
        }
    }

    public bool IsAgentOnline(string computerId) =>
        _agents.TryGetValue(computerId, out var agent) && agent.Socket.State == WebSocketState.Open;

    public async Task RunAgentReceiveLoopAsync(string computerId, WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        using var messageStream = new MemoryStream();

        try
        {
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                messageStream.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, cancellationToken);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    messageStream.Write(buffer, 0, result.Count);
                    if (messageStream.Length > 45 * 1024 * 1024)
                    {
                        throw new InvalidOperationException("Relay frame exceeded maximum size.");
                    }
                }
                while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    continue;
                }

                RelayEnvelope? envelope;
                try
                {
                    envelope = JsonSerializer.Deserialize<RelayEnvelope>(messageStream.GetBuffer().AsSpan(0, (int)messageStream.Length));
                }
                catch (JsonException)
                {
                    continue;
                }

                if (envelope is null || string.IsNullOrWhiteSpace(envelope.Id))
                {
                    continue;
                }

                if (envelope.Kind == "response" && _pending.TryRemove(envelope.Id, out var pending))
                {
                    pending.Tcs.TrySetResult(envelope);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        finally
        {
            UnregisterAgent(computerId, socket);
        }
    }

    public async Task<RelayEnvelope?> ForwardRequestAsync(
        string computerId,
        string method,
        string pathAndQuery,
        Dictionary<string, string> headers,
        byte[] body,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (!_agents.TryGetValue(computerId, out var agent) || agent.Socket.State != WebSocketState.Open)
        {
            return null;
        }

        var correlationId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<RelayEnvelope?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[correlationId] = new PendingRequest(agent, tcs);

        try
        {
            var envelope = new RelayEnvelope(
                Id: correlationId,
                Kind: "request",
                Method: method,
                Path: pathAndQuery,
                Headers: headers,
                BodyBase64: body.Length > 0 ? Convert.ToBase64String(body) : string.Empty);

            var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(envelope);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            await agent.SendLock.WaitAsync(timeoutCts.Token);
            try
            {
                if (agent.Socket.State != WebSocketState.Open)
                {
                    UnregisterAgent(computerId, agent.Socket);
                    return null;
                }

                await agent.Socket.SendAsync(payloadBytes, WebSocketMessageType.Text, endOfMessage: true, timeoutCts.Token);
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
            {
                UnregisterAgent(computerId, agent.Socket);
                return null;
            }
            finally
            {
                agent.SendLock.Release();
            }

            using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled());
            return await tcs.Task;
        }
        finally
        {
            _pending.TryRemove(correlationId, out _);
        }
    }
}
