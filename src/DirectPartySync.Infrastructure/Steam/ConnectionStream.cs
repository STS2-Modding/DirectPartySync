using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using Godot;
using Steamworks;
using MegaCrit.Sts2.Core.Multiplayer.Transport.Steam;
using MegaCrit.Sts2.Core.Platform.Steam;

namespace DirectPartySync.Infrastructure;

internal static partial class SteamParty
{
    private sealed class Pipe(HSteamNetConnection connection, ulong lobby, ulong player) : Stream
    {
        internal HSteamNetConnection Connection => connection;
        internal ulong Lobby => lobby;
        internal ulong Player => player;
        internal bool Serving;
        internal int Speed = Rate;
        private DateTime adapted = DateTime.UtcNow;
        internal long Through;
        internal TimeSpan AdaptSpan { get; private set; }
        internal bool AdaptDue()
        {
            if (!opened.Task.IsCompletedSuccessfully || DateTime.UtcNow - adapted < TimeSpan.FromSeconds(1)) return false;
            AdaptSpan = DateTime.UtcNow - adapted;
            adapted = DateTime.UtcNow;
            return true;
        }
        internal int Chunks, Waits;
        internal TimeSpan Waited { get; private set; }
        private DateTime measured = DateTime.UtcNow;
        private readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>();
        private byte[] current = [];
        private int offset;
        private bool closed;

        internal Task Opened => opened.Task;
        internal void Open() => opened.TrySetResult();
        internal void Feed(byte[] data) => incoming.Writer.TryWrite(data);
        internal void Ended(string reason)
        {
            opened.TrySetException(Coded.IO(new Msg("steam.error.connectionLost", reason)));
            incoming.Writer.TryComplete();
        }
        internal bool Due()
        {
            if (!opened.Task.IsCompletedSuccessfully || DateTime.UtcNow - measured < TimeSpan.FromSeconds(3)) return false;
            measured = DateTime.UtcNow;
            return true;
        }

        internal async ValueTask Send(byte type, ReadOnlyMemory<byte> payload, CancellationToken stop)
        {
            if (payload.Length > MaxPayload) throw new IOException("Steam packet exceeds transfer chunk limit");
            var packet = new byte[1 + payload.Length];
            packet[0] = type;
            payload.CopyTo(packet.AsMemory(1));
            // Only a full queue makes this wait: waiting after every block would tie the speed to the frame rate.
            var full = new System.Diagnostics.Stopwatch();
            var stuck = new System.Diagnostics.Stopwatch();
            int least = int.MaxValue;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                if (closed || !IsMember(lobby, player)) throw Coded.IO(new Msg("steam.error.peerLeft"));
                var memory = GCHandle.Alloc(packet, GCHandleType.Pinned);
                EResult result;
                try
                {
                    result = SteamNetworkingSockets.SendMessageToConnection(connection, memory.AddrOfPinnedObject(),
                        (uint)packet.Length, Reliable, out _);
                }
                finally { memory.Free(); }
                if (result == EResult.k_EResultOK) break;
                if (result != EResult.k_EResultLimitExceeded) throw Coded.IO(new Msg("steam.error.transfer", result));
                if (!full.IsRunning) { full.Start(); stuck.Start(); Waits++; }
                // A slow line empties the queue slowly; only one that moves nothing at all is given up.
                var status = new SteamNetConnectionRealTimeStatus_t();
                var lane = new SteamNetConnectionRealTimeLaneStatus_t();
                if (SteamNetworkingSockets.GetConnectionRealTimeStatus(connection, ref status, 0, ref lane) == EResult.k_EResultOK &&
                    status.m_cbPendingReliable + status.m_cbSentUnackedReliable is var waiting && waiting < least)
                {
                    least = waiting;
                    stuck.Restart();
                }
                if (stuck.Elapsed > TimeSpan.FromSeconds(30)) throw Coded.IO(new Msg("steam.error.queue"));
                await Task.Delay(10, stop);
            }
            Waited += full.Elapsed;
            Chunks++;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            if (offset == current.Length)
            {
                // The player who receives only ever waits for what is already on its way, so a long silence
                // means it is not coming. The host's side waits for the other player's answer instead.
                using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                if (!Serving) silence.CancelAfter(TimeSpan.FromSeconds(60));
                byte[]? data;
                try
                {
                    if (!await incoming.Reader.WaitToReadAsync(silence.Token) || !incoming.Reader.TryRead(out data))
                        return 0;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw Coded.IO(new Msg("steam.error.silence"));
                }
                current = data;
                offset = 1; // the message type
            }
            int count = Math.Min(current.Length - offset, buffer.Length);
            current.AsMemory(offset, count).CopyTo(buffer);
            offset += count;
            return count;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (closed) throw new IOException("Steam transfer stream is closed");
            return buffer.IsEmpty ? ValueTask.CompletedTask : Send(Data, buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !closed)
            {
                closed = true;
                Pipes.Remove(connection.m_HSteamNetConnection);
                opened.TrySetException(Coded.IO(new Msg("steam.error.closed")));
                _ = opened.Task.Exception;
                incoming.Writer.TryComplete();
                // Linger, so what was just queued (the receipt, the verification) still arrives.
                if (Ready) SteamNetworkingSockets.CloseConnection(connection, 1000, "done", true);
            }
            base.Dispose(disposing);
        }
    }
}
