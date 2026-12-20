using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using BenchmarkDotNet.Attributes;
using Fluxzy.Certificates;
using Fluxzy.Core;
using Fluxzy.Core.Breakpoints;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions.HighLevelActions;
using Fluxzy.Rules.Filters;
using Action = Fluxzy.Rules.Action;

namespace Fluxzy.Benchmarks;

/// <summary>
///     Locates the ClientHello captured from real clients, which belong to the test project.
/// </summary>
internal static class ClientHelloCaptures
{
    private const string RelativeDirectory = "test/Fluxzy.Tests/_Files/ClientHello";

    public static byte[] Read(string name)
    {
        var fileName = name + ".bin";
        var local = Path.Combine(AppContext.BaseDirectory, "_Files", "ClientHello", fileName);

        if (File.Exists(local))
            return File.ReadAllBytes(local);

        // BenchmarkDotNet runs from a generated folder: look for the repository above it.
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent) {
            var candidate = Path.Combine(directory.FullName, RelativeDirectory, fileName);

            if (File.Exists(candidate))
                return File.ReadAllBytes(candidate);
        }

        throw new FileNotFoundException($"ClientHello capture not found: {fileName}");
    }
}

/// <summary>
///     What collecting a fingerprint costs once the bytes are there, on ClientHello captured
///     from real clients.
///
///     Run: dotnet run -c Release -- --filter *ClientHelloFingerprintBenchmark*
/// </summary>
[MemoryDiagnoser]
public class ClientHelloFingerprintBenchmark
{
    private readonly ClientHelloFingerprintCache _cache = new();
    private byte[] _records = null!;
    private ClientHelloReader _reader = null!;
    private ReplayableStream _stream = null!;

    [Params("chrome", "firefox", "curl-openssl", "java-jsse")]
    public string Client { get; set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        _records = ClientHelloCaptures.Read(Client);
        _reader = new ClientHelloReader(_cache);
        _stream = new ReplayableStream(_records);

        // The client is known from now on: what is measured is the steady state.
        Fingerprint();
    }

    /// <summary>
    ///     Locating the ClientHello in its record and parsing it.
    /// </summary>
    [Benchmark]
    public int Parse()
    {
        ClientHelloFraming.Inspect(_records, out var frame);
        ClientHelloFraming.TryGetHandshake(_records, frame, default, out var handshake);
        ClientHelloParser.TryParse(handshake, out var view);

        return view.ExtensionCount;
    }

    /// <summary>
    ///     Parsing, then finding the shared fingerprint of a client that was already seen.
    /// </summary>
    [Benchmark]
    public object Fingerprint()
    {
        ClientHelloFraming.Inspect(_records, out var frame);
        ClientHelloFraming.TryGetHandshake(_records, frame, default, out var handshake);
        ClientHelloParser.TryParse(handshake, out var view);

        return _cache.GetOrAdd(view);
    }

    /// <summary>
    ///     The whole collection as the proxy does it: reading the bytes from a stream, the
    ///     fingerprint, and the stream that gives the bytes back to the handshake.
    /// </summary>
    [Benchmark]
    public async ValueTask<object?> ReadFromStream()
    {
        _stream.Rewind();

        var result = await _reader.ReadAsync(_stream, ClientHelloParts.Fingerprint, null, CancellationToken.None);

        // Consume what is given back, as the handshake does: the pooled buffer is then returned.
        var buffer = _stream.Scratch;

        while (await result.Stream.ReadAsync(buffer) > 0) {
        }

        return result.Fingerprint;
    }

    /// <summary>
    ///     A stream that delivers the same bytes again and again, and is never closed.
    /// </summary>
    private sealed class ReplayableStream : Stream
    {
        private readonly byte[] _data;
        private int _position;

        public ReplayableStream(byte[] data)
        {
            _data = data;
            Scratch = new byte[data.Length];
        }

        public byte[] Scratch { get; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _data.Length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public void Rewind()
        {
            _position = 0;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = Math.Min(buffer.Length, _data.Length - _position);

            _data.AsSpan(_position, count).CopyTo(buffer.Span);
            _position += count;

            return new ValueTask<int>(count);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count)).Result;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}

/// <summary>
///     What collecting the fingerprint costs on the path of a client: a new TCP connection, a
///     CONNECT, a TLS handshake and one request, for each operation. The response is mocked,
///     so nothing but the client side of the proxy is exercised.
///     "None" is the proxy as it runs when no rule reads the fingerprint.
///
///     Run: dotnet run -c Release -- --filter *ClientHelloCollectionBenchmark*
/// </summary>
[MemoryDiagnoser]
public class ClientHelloCollectionBenchmark
{
    private const int ConnectionsPerInvocation = 32;
    private const string Host = "benchmark.fluxzy.test";

    private static readonly byte[] ConnectRequest =
        Encoding.ASCII.GetBytes($"CONNECT {Host}:443 HTTP/1.1\r\nHost: {Host}:443\r\n\r\n");

    private static readonly byte[] GetRequest =
        Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {Host}\r\nConnection: close\r\n\r\n");

    private static readonly SslClientAuthenticationOptions SslOptions = new() {
        TargetHost = Host,
        RemoteCertificateValidationCallback = (_, _, _, _) => true
    };

    private Proxy _proxy = null!;
    private IPEndPoint _endPoint = null!;

    [Params("None", "InHandshake", "BeforeAuthorityRules")]
    public string Capture { get; set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        var setting = FluxzySetting.CreateLocalRandomPort();
        var capture = Enum.Parse<ClientHelloCaptureMode>(Capture);

        setting.ClearAlterationRules();
        setting.AddAlterationRules(new Rule(new ConsumerAction(capture), AnyFilter.Default));
        setting.ConfigureRule().WhenAny().ReplyText("ok");

        _proxy = new Proxy(setting,
            new CertificateProvider(setting.CaCertificate, new InMemoryCertificateCache()),
            new DefaultCertificateAuthorityManager());

        _endPoint = _proxy.Run().First();
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        await _proxy.DisposeAsync();
    }

    [Benchmark(OperationsPerInvoke = ConnectionsPerInvocation)]
    public async Task<int> NewTlsConnection()
    {
        var total = 0;
        var buffer = new byte[1024];

        for (var i = 0; i < ConnectionsPerInvocation; i++) {
            using var client = new TcpClient { NoDelay = true };

            await client.ConnectAsync(_endPoint);

            var stream = client.GetStream();

            await stream.WriteAsync(ConnectRequest);

            // "HTTP/1.1 200 ...\r\n\r\n" comes in a single segment on loopback, but do not rely on it.
            var received = 0;

            while (received < 4 || !buffer.AsSpan(received - 4, 4).SequenceEqual("\r\n\r\n"u8)) {
                var read = await stream.ReadAsync(buffer.AsMemory(received));

                if (read == 0)
                    throw new IOException("The proxy closed the connection before accepting the tunnel");

                received += read;
            }

            await using var ssl = new SslStream(stream, false);

            await ssl.AuthenticateAsClientAsync(SslOptions);
            await ssl.WriteAsync(GetRequest);

            int count;

            while ((count = await ssl.ReadAsync(buffer)) > 0) {
                total += count;
            }
        }

        return total;
    }

    /// <summary>
    ///     A rule that reads the fingerprint, which is what makes the proxy collect it.
    /// </summary>
    private sealed class ConsumerAction : Action, IClientHelloConsumer
    {
        public ConsumerAction(ClientHelloCaptureMode capture)
        {
            ClientHelloCapture = capture;
        }

        public ClientHelloCaptureMode ClientHelloCapture { get; }

        public int Collected { get; private set; }

        public override FilterScope ActionScope => FilterScope.RequestHeaderReceivedFromClient;

        public override string DefaultDescription => "Reads the ClientHello fingerprint";

        public override ValueTask InternalAlter(
            ExchangeContext context, Exchange? exchange, Connection? connection, FilterScope scope,
            BreakPointManager breakPointManager)
        {
            if (context.ClientHello != null)
                Collected++;

            return default;
        }
    }
}
