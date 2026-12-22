using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Commande SSH sur une connexion ouverte. La fermeture de l'entrée arrête la session ; un signal serait refusé à root.</summary>
internal sealed class SshTransport : ILinuxTransport
{
    private readonly SshCommand _command;
    private string? _errors;

    public SshTransport(SshClient client, string command)
    {
        _command = client.CreateCommand(command, Encoding.UTF8);
        _command.CommandTimeout = Timeout.InfiniteTimeSpan;
        var run = _command.ExecuteAsync();
        Input = _command.CreateInputStream();
        Output = new Reader(_command.OutputStream);
        Exit = WaitAsync(run);
    }

    public Stream Input { get; }

    public Stream Output { get; }

    public Task<int?> Exit { get; }

    public string Errors
    {
        get
        {
            if (!Exit.IsCompleted)
            {
                return string.Empty;
            }

            try
            {
                return _errors ??= _command.Error;
            }
            catch (ObjectDisposedException)
            {
                return _errors ?? string.Empty;
            }
        }
    }

    public void Kill()
    {
        try
        {
            Input.Dispose();
            if (!Exit.IsCompleted)
            {
                _command.CancelAsync(forceKill: true);
            }
        }
        catch (Exception ex) when (ex is SshException or IOException or InvalidOperationException)
        {
            // Liaison déjà coupée.
        }
    }

    public async ValueTask DisposeAsync()
    {
        Kill();
        try
        {
            await Exit.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // La machine ne répond plus.
        }

        _command.Dispose();
    }

    private async Task<int?> WaitAsync(Task run)
    {
        try
        {
            await run.ConfigureAwait(false);
            return _command.ExitStatus;
        }
        catch (Exception ex) when (ex is SshException or IOException or InvalidOperationException or OperationCanceledException or System.Net.Sockets.SocketException)
        {
            return null;
        }
    }

    /// <summary>Sortie dont une liaison coupée est une erreur d'entrée-sortie, comme pour un tube.</summary>
    private sealed class Reader(Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            try
            {
                return inner.Read(buffer, offset, count);
            }
            catch (SshException ex)
            {
                throw new IOException(ex.Message, ex);
            }
        }

        // La lecture de SSH.NET attend sans tenir compte de l'annulation : elle se fait à part.
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var bytes = new byte[Math.Min(buffer.Length, 128 * 1024)];
            var read = await Task.Factory.StartNew(() => Read(bytes, 0, bytes.Length), CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
            bytes.AsMemory(0, read).CopyTo(buffer);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
