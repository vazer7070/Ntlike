using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Commande SSH sur une connexion ouverte. La fermeture de l'entrée arrête la session ; un signal serait refusé à root.</summary>
internal sealed class SshTransport : ILinuxTransport
{
    private readonly SshCommand _command;
    private string? _errors;

    public SshTransport(SshClient client, string command, CancellationToken lost)
    {
        _command = client.CreateCommand(command, Encoding.UTF8);
        _command.CommandTimeout = Timeout.InfiniteTimeSpan;
        var run = _command.ExecuteAsync();
        Input = new Writer(_command.CreateInputStream());
        Output = new Reader(_command.OutputStream, lost);
        Exit = WaitAsync(run.WaitAsync(lost));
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

    public void Kill() => Kill(TimeSpan.FromMilliseconds(300));

    /// <summary>
    /// Ferme l'entrée, puis arrête la commande si elle ne finit pas d'elle-même. Un signal envoyé à une commande qui vient de finir
    /// ferait couper toute la liaison par le serveur, comme une fin d'entrée : d'où l'attente, et rien si elle est finie.
    /// </summary>
    private void Kill(TimeSpan patience)
    {
        try
        {
            if (Exit.IsCompleted)
            {
                return;
            }

            Input.Dispose();
            if (!Exit.Wait(patience))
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
        try
        {
            await Task.Run(() => Kill(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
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

    /// <summary>Entrée dont une liaison coupée est une erreur d'entrée-sortie, comme pour un tube.</summary>
    private sealed class Writer(Stream inner) : Stream
    {
        private bool _closed;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => Guard(() => inner.Write(buffer, offset, count));

        public override void Flush() => Guard(inner.Flush);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_closed)
            {
                _closed = true;
                Guard(inner.Dispose);
            }

            base.Dispose(disposing);
        }

        // SSH.NET lève une référence nulle quand la liaison est fermée pendant un envoi.
        private static void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is SshException or ObjectDisposedException or NullReferenceException or System.Net.Sockets.SocketException or InvalidOperationException)
            {
                throw new IOException("Liaison coupée.", ex);
            }
        }
    }

    /// <summary>Sortie dont une liaison coupée est une erreur d'entrée-sortie, comme pour un tube.</summary>
    private sealed class Reader(Stream inner, CancellationToken lost) : Stream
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
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lost);
            try
            {
                var read = await Task.Factory.StartNew(() => Read(bytes, 0, bytes.Length), CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default)
                    .WaitAsync(stop.Token).ConfigureAwait(false);
                bytes.AsMemory(0, read).CopyTo(buffer);
                return read;
            }
            catch (OperationCanceledException ex) when (lost.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new IOException("La machine ne répond plus.", ex);
            }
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
