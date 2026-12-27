<div align="center">
    
![alt text](assets/full-logo.png "Title")

<hr/>

[![Fluxzy.Core](https://img.shields.io/nuget/v/Fluxzy.Core.svg?label=Fluxzy.Core&logo=nuget)](https://www.nuget.org/packages/Fluxzy.Core)
[![Fluxzy.Core](https://img.shields.io/nuget/v/Fluxzy.Core.svg?label=Fluxzy.Core.Pcap&logo=nuget)](https://www.nuget.org/packages/Fluxzy.Core.Pcap)
[![build](https://github.com/haga-rak/fluxzy.core/actions/workflows/ci.yml/badge.svg)](https://github.com/haga-rak/fluxzy.core/actions/workflows/ci.yml)
[![codecov](https://codecov.io/gh/haga-rak/fluxzy.core/graph/badge.svg?token=AD5R7Q1FHJ)](https://codecov.io/gh/haga-rak/fluxzy.core)
[![Docker Image Version](https://img.shields.io/docker/v/fluxzy/fluxzy?label=docker&color=7155ab)](https://hub.docker.com/r/fluxzy/fluxzy)
[![Homebrew](https://img.shields.io/badge/homebrew-fluxzy-FBB040?logo=homebrew&logoColor=white)](https://github.com/haga-rak/homebrew-fluxzy)
[![WinGet](https://img.shields.io/badge/winget-Fluxzy.Fluxzy-0078D4?logo=windows&logoColor=white)](https://github.com/microsoft/winget-pkgs/tree/master/manifests/f/Fluxzy/Fluxzy)
[![npm](https://img.shields.io/npm/v/@fluxzy/cli?label=npm&logo=npm)](https://www.npmjs.com/package/@fluxzy/cli)

[Features](#-key-features) | [Quick usage (CLI)](#using-the-cli) | [Quick usage (.NET)](#integrate-with-a-net-application) | [Quick usage (Docker)](#using-docker-container) | [Documentation](https://docs.fluxzy.io/documentation/core/introduction.html) | [Build](#-build) | [License](LICENSE.md) | [Releases](https://github.com/haga-rak/fluxzy.core/releases)

</div>

<i>A [fast](https://fluxzy.io/resources/blogs/performance-benchmark-fluxzy-mitmproxy-mitmdump-squid) and fully streamed MITM proxy to intercept, record, and modify HTTP/1, HTTP/2, WebSocket, and gRPC traffic, whether in plain or secured with TLS.</i>

Fluxzy is a man-in-the-middle (MITM) proxy that acts as both client and server, enabling interception and modification of HTTP/1, HTTP/2, WebSocket, and gRPC traffic. It's designed for high performance, using full streaming to minimize overhead, while response bodies exceeding the initial buffer are fully stored in memory for inspection. Fluxzy supports configuration-driven setups through rule files, allowing easy reuse and switching of configurations between CLI, .NET applications, and the Fluxzy Desktop application without additional effort.

Fluxzy can be used as a CLI tool, a Docker container or a .NET library and is used under the hood by [Fluxzy Desktop](https://www.fluxzy.io/download) which is a cross-platform HTTP debugger.

### Supported Proxy Protocols

| Protocol | Description |
|----------|-------------|
| **HTTP CONNECT** | Standard forward proxy tunneling for HTTPS traffic |
| **SOCKS5** | Full SOCKS5 support with no-auth and username/password authentication (RFC 1928) |
| **Reverse Proxy** | Secure (TLS) and plain HTTP modes for backend service proxying |
| **System Proxy** | Transparent system-wide interception via OS proxy settings |

Protocol detection is automatic: clients can connect using either HTTP CONNECT or SOCKS5 on the same listening port.

## ⚙️ Key Features

- [Intercepts HTTP/1.1, HTTP/2, WebSocket, and gRPC traffic](examples/Samples.No004.BasicAlterations/Program.cs)
- [Intercepts and inspects gRPC calls through the proxy](examples/Samples.No023.GrpcThroughProxy/Program.cs) (requires `SetServeH2(true)` since gRPC relies on HTTP/2 framing)
- [Acts as a system-wide proxy](examples/Samples.No006.CaptureOsTraffic/Program.cs)  
- [Captures and exports deciphered raw packets in PCAP format](examples/Samples.No003.RawCapture/Program.cs)  
- [Offers a choice of TLS providers: .NET native or BouncyCastle](https://docs.fluxzy.io/api/Fluxzy.FluxzySetting.html#Fluxzy_FluxzySetting_UseBouncyCastleSslEngine)
- [Exports sessions as HTTP Archive (HAR) or Fluxzy Archive](examples/Samples.No001.RecordAsHarOrFxzy/Program.cs)  
- [Manages custom certificates](https://www.fluxzy.io/resources/cli/command-cert)  
- [Impersonates JA4 fingerprints and custom HTTP/2 settings](examples/Samples.No016.ImpersonateBrowser/Program.cs)
- [Presents the TLS and HTTP/2 fingerprints of each client to the remote server](examples/Samples.No027.MirrorClientFingerprint/Program.cs)

## 🧪 Key Traffic Modification Features

- [Add, remove, or modify request and response headers](examples/Samples.No013.ModifyHeaders/Program.cs)  
- [Transform request](examples/Samples.No017.TransformRequestBody/Program.cs) and [transform response](examples/Samples.No018.TransformResponseBody/Program.cs) bodies from the original content  
- [Mock or substitute request and response bodies](examples/Samples.No010.MockResponse/Program.cs) 
- [Forward](https://www.fluxzy.io/rule/item/forwardAction), redirect, [spoof DNS](https://www.fluxzy.io/rule/item/spoofDnsAction), [block or connections](https://www.fluxzy.io/rule/item/abortAction) 
- [Inject HTML snippets into request and response bodies](examples/Samples.No009.InjectCodeSnippet/Program.cs)  
- [Remove cache directives](https://www.fluxzy.io/rule/item/removeCacheAction), add [request](examples/Samples.No011.AddRequestCookie/Program.cs) and [response](examples/Samples.No012.AddResponseCookie/Program.cs) cookies
- [Serve static directory](https://www.fluxzy.io/rule/item/serveDirectoryAction) 
- [Provide a specific TLS certificate for a given host](https://fluxzy.io/rule/item/setClientCertificateAction)
- [Provide a specific certificate for a host](https://www.fluxzy.io/rule/item/useCertificateAction)

You can browse this [dedicated search page](https://www.fluxzy.io/rule/find/) to see all built-in actions available.


## 📘 Usage

### Using the CLI

![Fluxzy CLI Pretty Output](assets/fluxzy-pretty-cli-preview.png)

| Fluxzy CLI | Version |
| --- | --- |
| Windows |   [![win32](https://fluxzy.io/misc/badge/cli/Windows32)  ![win64](https://fluxzy.io/misc/badge/cli/Windows64)      ![winArm64](https://fluxzy.io/misc/badge/cli/WindowsArm64)](https://www.fluxzy.io/download#cli)     | 
|macOS |  [![osx64](https://fluxzy.io/misc/badge/cli/Osx64)  ![osxArm64](https://fluxzy.io/misc/badge/cli/OsxArm64)](https://www.fluxzy.io/download#cli)   | 
| Linux |  [![linux64](https://fluxzy.io/misc/badge/cli/Linux64)  ![linuxArm64](https://fluxzy.io/misc/badge/cli/LinuxArm64)](https://www.fluxzy.io/download#cli)   |

#### CLI Installation

**Windows (winget):**
```bash
winget install Fluxzy.Fluxzy
```

**macOS (Homebrew):**
```bash
brew tap haga-rak/fluxzy
brew install fluxzy
```

**npm (Windows, macOS, Linux):**
```bash
npm install -g @fluxzy/cli
```

Or run directly without installing:
```bash
npx @fluxzy/cli start --llo
```

Alternatively, you can download the binaries directly from the [releases page](https://github.com/haga-rak/fluxzy.core/releases) or [fluxzy.io](https://www.fluxzy.io/download#cli).

Whichever way it was installed, fluxzy updates itself with:
```bash
fluxzy update           # through winget, Homebrew or npm, or in place for a downloaded archive
fluxzy update --check   # only tell whether a newer version exists
```

<details>
    <summary><code>fluxzy</code> root commands</summary>
    
```bash
Usage:
  fluxzy [command] [options]

Options:
  -v, --version   Show version information
  -?, -h, --help  Show help and usage information

Commands:
  start                                   Start a capturing session
  run <command>                           Run a command through a capturing session that ends when the command exits
  stop <ready-file>                       End a capturing session started with --ready-file and wait until it is over
  cert, certificate                       Manage root certificates used by the fluxzy
  pack <input-directory> <output-file>    Export a fluxzy result directory to a specific archive format, or convert
                                          an archive file to another format
  dis, dissect <input-file-or-directory>  Read content of a previously captured file or directory.
  diff <a> <b>                            Compare two captures, or two exchanges with --id
  replay <input-file-or-directory>        Send the requests of a capture again and record the new exchanges
  rule                                    List the filters and actions of rule files, check a rule file
  tls-client                              See the TLS fingerprint (JA4) of clients, and what the database of known
                                          TLS clients says of them
  shell <command>                         Open a shell, or run a command, whose HTTP clients go through a running
                                          fluxzy instance and trust its root certificate
```  
</details>

<details>
    <summary><code>fluxzy start</code> options </summary>
    
```bash
Usage:
  fluxzy start [options]

Options:
  --llo                                                Listen on localhost address with default port. Same as -l
                                                       127.0.0.1/44344 [default: False]
  --lany                                               Listen on all interfaces with default port (44344) [default: False]
  -l, --listen-interface <listen-interface>            Set up the binding addresses. Default value is "127.0.0.1:44344" which
                                                       will listen to localhost on port 44344. 0.0.0.0 to listen on all
                                                       interface with the default port. Use port 0 to let OS assign a random
                                                       available port. Accepts multiple values. [default: 127.0.0.1:44344]
  -o, --output-file <output-file>                      Output the captured traffic to an archive file []
  -d, --dump-folder <dump-folder>                      Output the captured traffic to folder
  -r, --rule-file <rule-file>                          Use a fluxzy rule file. See more at :
                                                       https://www.fluxzy.io/resources/documentation/the-rule-file
  -R, --rule-stdin                                     Read rule from stdin
  -sp, --system-proxy                                  Try to register fluxzy as system proxy when started [default: False]
  -k, --insecure                                       Skip remote certificate validation globally. Use
                                                       `SkipRemoteCertificateValidationAction` for specific host only
                                                       [default: False]
  -ss, --skip-ssl-decryption                           Disable ssl traffic decryption [default: False]
  -b, --bouncy-castle                                  Use Bouncy Castle as SSL/TLS provider for every connection to a remote.
                                                       Without it, only the connections that present a TLS fingerprint
                                                       (impersonation, mirror) go through Bouncy Castle [default: False]
  --mirror-fingerprint                                 Present the TLS and HTTP/2 fingerprints of each client to the remote:
                                                       the connection to the remote is opened with the ClientHello the client
                                                       sent to fluxzy, so the remote sees the JA3 and JA4 of the client, and
                                                       its HTTP/2 connection opens as the one of the client did. HTTP/2 is then
                                                       offered to clients without --serve-h2. Same as
                                                       `MirrorClientFingerprintAction` on every exchange, placed before the
                                                       rules of the rule file [default: False]
  --mirror-policy <best-effort|exact>                  What a mirrored fingerprint does with what the client offers and fluxzy
                                                       cannot negotiate. best-effort leaves it out: a handshake never fails
                                                       because of the mirror, but the JA4 seen by the remote may differ. exact
                                                       offers it as the client did: the exchange is answered with a 528 when
                                                       the handshake fails because of it. The same for HTTP/2, where fluxzy
                                                       cannot honour server push and frames above 128 KB: best-effort announces
                                                       push as disabled and a lower frame size, exact announces what the client
                                                       did [default: BestEffort]
  --collect-fingerprint                                Read the TLS fingerprint of every client, so that each captured exchange
                                                       holds the JA4 of its client (`clientJa4`), and its HTTP/2 fingerprint
                                                       (`clientH2Fingerprint`) when the client speaks HTTP/2 to fluxzy. Without
                                                       it, a fingerprint is read only when a rule uses it [default: False]
  --tls-client-db <tls-client-db>                      Add the entries of a file to the TLS clients that `TlsClientNameFilter`
                                                       knows by name. One entry per line: `ja4;name;platform;version;h2`, where
                                                       platform, version and h2 are optional. h2 is the HTTP/2 fingerprint of
                                                       the client with its settings separated by a comma, as
                                                       `1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p`. A line that starts
                                                       with # is a comment []
  --no-builtin-tls-clients                             With --tls-client-db, know only the TLS clients of the file, without
                                                       the ones shipped with fluxzy [default: False]
  -c, --include-dump                                   Include tcp dumps on captured output [default: False]
  --external-capture                                   Indicates that the raw capture will be done by an external process
                                                       [default: False]
  --capture-loopback                                   Also capture raw packets on the loopback interface (requires
                                                       --include-dump) [default: False]
  -t, --trace                                          Output trace on stdout [default: False]
  -i, --install-cert                                   Install root CA in current cert store if absent (require higher
                                                       privilege) [default: False]
  --no-cert-cache                                      Don't cache generated certificate on file system [default: False]
  --cert-file <cert-file>                              Substitute the default CA certificate with a compatible PKCS#12 (p12,
                                                       pfx) root CA certificate for SSL decryption
  --cert-password <cert-password>                      Set the password of certfile if any
  --parse-ua                                           Parse user agent [default: False]
  --use-502                                            Use 502 status code for upstream error instead of 528. [default: False]
  --mode <Regular|ReversePlain|ReverseSecure>          Set proxy mode [default: Regular]
  --mode-reverse-port <mode-reverse-port>              Set the remote authority port when --mode ReverseSecure or --mode
                                                       ReversePlain is set []
  --proxy-auth-basic <proxy-auth-basic>                Require a basic authentication. Username and password shall be
                                                       provided in this format: username:password. Values can be provided in
                                                       a percent encoded format. []
  --request-buffer <request-buffer>                    Set the default request buffer []
  --max-upstream-connection <max-upstream-connection>  Maximum connection per upstream host [default: 16]
  -n, --max-capture-count <max-capture-count>          Exit after a specified count of exchanges []
  --enable-process-tracking                            Enable tracking of the local process that initiated each request. Only
                                                       works for connections originating from localhost. [default: False]
  --no-android-emulator                                Disable inclusion of Android emulator host (10.0.2.2) in self
                                                       detection. By default, Fluxzy considers 10.0.2.2 as a local address
                                                       for Android emulator compatibility. [default: False]
  -p, --pretty                                         Enable interactive pretty output with live exchange table and
                                                       statistics panel [default: False]
  --pretty-max-rows <pretty-max-rows>                  Maximum number of exchanges to keep in the pretty output buffer
                                                       [default: 2000]
  --ready-file <ready-file>                            Write a JSON file once the proxy accepts connections, holding the
                                                       process id, the listen endpoints, the output paths and the paths of
                                                       the root CA exported as PEM (alone, and appended to the system root
                                                       certificates). The file is removed when the session is over. `fluxzy
                                                       stop <ready-file>` ends the session from another process []
  --watch-rules                                        Apply the rule file again each time it changes, without restarting. A
                                                       file that is not valid leaves the current rules in place. The file of
                                                       --tls-client-db is read again the same way [default: False]
  --ndjson                                             Print one JSON object per completed exchange on stdout (newline
                                                       delimited), with the schema of `dissect --ndjson`. Status messages go
                                                       to stderr. Body lengths are present only when the session is archived
                                                       (-d or -o) [default: False]
  --timeout <timeout>                                  End the session after this many seconds []
  --idle-timeout <idle-timeout>                        End the session when no exchange is in progress and none happened for
                                                       this many seconds []
  -?, -h, --help                                       Show help and usage information
```  
</details>



<details>
    <summary>Scripting a capture</summary>

Capture what a command sends, without handling the proxy yourself. The command gets the proxy and CA
environment variables, and `fluxzy run` returns its exit code:

```bash
fluxzy run -o capture.fxzy -- curl https://www.example.com
fluxzy dissect capture.fxzy --ndjson
```

Or keep a session in the background and end it when you are done:

```bash
fluxzy start -l 127.0.0.1:0 -o capture.fxzy --ready-file ready.json &

# ready.json appears once the proxy accepts connections
port=$(jq '.endpoints[0].port' ready.json)
curl -x http://127.0.0.1:$port --cacert $(jq -r .caBundlePath ready.json) https://www.example.com

fluxzy stop ready.json   # returns once capture.fxzy is packed
```

A rule can read an environment variable with `${env.NAME}`, for instance a token to add to the requests.
With `--hide-rule-env`, the command does not get the variables that the rules read:

```bash
API_TOKEN=... fluxzy run -r rule.yaml --hide-rule-env -- ./script.sh
```

`--timeout` and `--idle-timeout` end a session on their own, `--watch-rules` applies the rule file again
when it changes, and `--ndjson` prints each exchange as a JSON line while the session runs.
</details>

<details>
    <summary>TLS and HTTP/2 fingerprint of the client</summary>

A server that looks at JA3 or JA4 sees fluxzy, not the client behind it. `--mirror-fingerprint` opens the
connection to the remote with the ClientHello the client sent, and `--collect-fingerprint` keeps the JA4 of
each client in the capture:

```bash
fluxzy start --mirror-fingerprint --collect-fingerprint -o capture.fxzy
fluxzy dissect capture.fxzy -f "{client-ja4} {client-h2-fingerprint} {url}"
```

What the client offers and fluxzy cannot negotiate is left out by default, so a handshake never fails because
of the mirror. `--mirror-policy exact` offers it as the client did, and answers with a 528 when the handshake
fails because of it.

The same option mirrors HTTP/2. When the client and the remote both speak it, the connection to the remote
opens as the one of the client did: the same SETTINGS in the same order, the same WINDOW_UPDATE and PRIORITY
frames, the same first stream, and requests with the pseudo-headers in the order of the client and the
priority its first request carried. HTTP/2 is then offered to clients without `--serve-h2`. fluxzy cannot
honour server push and frames above 128 KB: by default push is announced as disabled and the frame size is
lowered, and `--mirror-policy exact` announces what the client did.

`H2ClientFingerprintFilter` selects exchanges on the HTTP/2 fingerprint of the client, written as
`SETTINGS|WINDOW_UPDATE|PRIORITY|pseudo-header order`, for instance
`1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p`. Like the mirror, a rule that holds it makes fluxzy offer
HTTP/2 to clients, and the fingerprint is kept in the capture.

`TlsClientFingerprintFilter` selects exchanges on the JA4 and `TlsClientNameFilter` on the name of a known
client. `--tls-client-db` adds your own clients to the ones shipped with fluxzy, one `ja4;name;platform;version;h2`
per line. Platform, version and h2 are optional; h2 is the HTTP/2 fingerprint the client was seen with, its
settings separated by a comma:

```bash
echo "t13d1011h2_61a7ad8aa9b6_3fcd1a44f3e3;Checkout probe;Linux" > clients.txt
fluxzy start --tls-client-db clients.txt -r rule.yaml
```

`fluxzy tls-client` shows fingerprints and writes these lines for you:

```bash
# Point a client to https://localhost:44345 and get the line of its fingerprints in clients.txt: its JA4, and
# its HTTP/2 fingerprint when it speaks HTTP/2. Use a host name: a client sends another JA4 to an IP address
fluxzy tls-client listen --name "Checkout probe" --platform Linux --append clients.txt

# The fingerprints of a capture, with the User-Agent headers sent with them
fluxzy tls-client scan capture.fxzy
fluxzy tls-client scan capture.fxzy --suggest >> clients.txt   # named after the User-Agent: read them first

fluxzy tls-client merge measured.txt --into clients.txt         # add the lines that tell something new
fluxzy tls-client list                                          # the clients shipped with fluxzy
fluxzy tls-client lookup t13d1516h2_8daaf6152771_02713d6af862   # who sends this JA4
fluxzy tls-client lookup t13d1516h2_8daaf6152771_d8a2da3f94cd --h2 "3:100;4:65536;2:0|1048510465|0|m,s,a,p"
                                                                # and who sends it with this HTTP/2 fingerprint
```
</details>

<details>
    <summary>Reading a capture</summary>

`dissect` reads a fluxzy archive, a dump directory, a HAR or a SAZ file. Filters combine, `--sort` orders the
result, and the output is a format string, JSON (`--json`) or one JSON object per line (`--ndjson`):

```bash
# The five slowest calls to an API that answered with an error
fluxzy dissect capture.fxzy --host "api.*" --status 4xx,5xx --sort duration:desc --limit 5 --ndjson

# Exchanges mentioning a text in their url, headers or decoded bodies
fluxzy dissect capture.fxzy --grep "invalid_token" -f "{id} {status} {url}"

# One exchange as a curl command, the messages of a websocket, a gRPC body
fluxzy dissect capture.fxzy -i 12 -f "{curl}"
fluxzy dissect capture.fxzy -i 13 -f "{ws-messages}"
fluxzy dissect capture.fxzy -i 14 -f "{response-body-proto}"

# Overview, with a breakdown by endpoint
fluxzy dissect summary capture.fxzy --group-by path
```

Run `fluxzy dissect --help` for the whole list of filters and format values.

Two captures can be compared, and a capture can be sent again:

```bash
fluxzy replay capture.fxzy -o replayed.fxzy
fluxzy diff capture.fxzy replayed.fxzy

# Two exchanges of one capture
fluxzy diff capture.fxzy --id 12,34

# From one format to another
fluxzy pack capture.fxzy capture.har
```
</details>

<details>
    <summary>Writing a rule file</summary>

The filters and actions are described by the CLI itself, and a rule file can be checked before it is used:

```bash
# What exists, and how one is written
fluxzy rule list --search cookie
fluxzy rule describe setRequestCookieAction

# Is this file right? Exits with 1 when it is not
fluxzy rule validate rule.yaml

# Which exchanges of a capture would each rule select?
fluxzy rule test rule.yaml capture.fxzy

# JSON schema of the rule file, for completion in a YAML editor
fluxzy rule schema > fluxzy-rule.schema.json
```
</details>

<details>
    <summary>Usage overview </summary>

The following highlights the basic way to use fluxzy with an optional rule file.
The ["rule file"](https://www.fluxzy.io/resources/documentation/the-rule-file) is a straightforward YAML file containing a list of directives that fluxzy will evaluate during proxying.

For more detailed documentation, visit [fluxzy.io](https://www.fluxzy.io/resources/cli/overview) or use the `--help` option available for each command.

Create a `rule.yaml` file as follows:

```yaml
rules:
  - filter:
      typeKind: requestHeaderFilter
      headerName: authorization # Select only requests with authorization header
      operation: regex
      pattern: "Bearer (?<BEARER_TOKEN>.*)" # A named regex instructs fluxzy
                                             # to extract the token from the authorization
                                             # header into the variable BEARER_TOKEN
    action:
      # Write the token to a file
      typeKind: FileAppendAction # Append the token to the file
      filename: token-file.txt # Save the token to token-file.txt
      text: "${authority.host} --> ${user.BEARER_TOKEN}\r\n"  # user.BEARER_TOKEN retrieves 
                                                              # the previously captured variable 
      runScope: RequestHeaderReceivedFromClient  # Run the action when the request header 
                                                 # is received from the client
  - filter:
      typeKind: anyFilter # Apply to any exchanges
    action:
      typeKind: AddResponseHeaderAction # Append a response header
      headerName: fluxzy
      headerValue: Passed through fluxzy 

```

The rule file above performs two actions:
  - It extract any BEARER token from the authorization header and write it to a file (`token-file.txt``)
  - It appends a response header (`fluxzy: Passed through fluxzy`) to all exchanges

For more information about the rule syntax, visit the [documentation](https://www.fluxzy.io/resources/documentation/the-rule-file) page.
Visit [directive search page](https://www.fluxzy.io/rule/find) to see all built-in filters and actions.


Then start fluxzy with the rule file

```bash
fluxzy start -r rule.yaml --install-cert -sp -o output.fxzy -c 
```

- `--install-cert`, `-sp`, `-o`, `-c`, `-r` are optional.

- `-o` will save all collected data in a fluxzy file. The file will be created only at the end of the capture session. 

- `-sp` will make fluxzy act as system proxy. The proxy settings will be reverted when fluxzy is stopped with SIGINT (Ctrl+C). The proxy settings won't be reverted if the fluxzy process is killed.

- `-c` will enable raw packet capture.

- `--install-cert` will install the default certificate on the current user. This option needs elevation and may trigger interactive dialogs on certain OS.

You can use the command [`dissect`](https://www.fluxzy.io/resources/cli/command-dissect) to read the fluxzy file or, alternatively, you can use [Fluxzy Desktop](https://www.fluxzy.io/download) to view it with a GUI. 

More command and options are available, including [exporting to HAR](https://www.fluxzy.io/resources/cli/command-pack#pack-a-fluxzy-dump-directory-into-a-fluxzy-archive) or [managing certificates](https://www.fluxzy.io/resources/cli/command-cert), you can run `--help` to see all available options and commands.

By default, fluxzy will bind to `127.0.0.1:44344`.

</details>

### Integrate with a .NET application

Install NuGet package `Fluxzy.Core`

```bash
dotnet add package Fluxzy.Core
```
Create a top-level statement console app, with .NET 10.0 or above:

```csharp
// Creating settings
var fluxzySetting = FluxzySetting
    .CreateDefault(IPAddress.Any, 44344);

// configure rules
fluxzySetting
    .ConfigureRule()
    .WhenAny()
    .Do(new AddResponseHeaderAction("x-fluxzy", "Captured by Fluxzy"))
    .WhenAll(new JsonResponseFilter(), new StatusCodeSuccessFilter())
    .Do(new MockedResponseAction(MockedResponseContent.CreateFromPlainText("Not allowed to return JSON", 403, "text/plain")));
    .When(new HtmlResponseFilter()) 
    .Do(new TransformResponseBodyAction(async (transformContext, bodyReader) => {
        var content = await bodyReader.ConsumeAsString();

        // Use bodyReader.ConsumeAsStream() to avoid reading the body into memory
        // and process it as a stream

        return new BodyContent(content.ToUpperInvariant());
    }));
// Create proxy instance and run it
await using var proxy = new Proxy(fluxzySetting);
var endpoints = proxy.Run();

Console.WriteLine($"Fluxzy is running on {endpoints.First().Address}:{endpoints.First().Port}");
Console.WriteLine("Press any key to stop the proxy and exit...");
Console.ReadKey();
```

More use cases are available in [examples directory](./examples/). The main documentation is available at [docs.fluxzy.io](https://docs.fluxzy.io).

### Using docker container

The CLI can be run from a [docker image](https://hub.docker.com/r/fluxzy/fluxzy).

```bash
docker run -it -p 44344:44344 fluxzy/fluxzy:latest start
```

To test: 

```bash
curl -x 127.0.0.1:44344 https://www.fluxzy.io
```

## 🏗️ Build

### Requirements

- .NET 11.0 SDK  
- Git Bash (required on Windows)  
- `libpcap` or an equivalent packet capture library (tests that collect PCAP files or install certificates require elevated privileges)  
- No IDE is required to build the application. For reference, the project has been developed and tested using Visual Studio 2022 and JetBrains Rider on Windows, macOS, and Linux

### Building the Project

To build the core components:

```bash
# Clone the repository
git clone https://github.com/haga-rak/fluxzy.core.git
cd fluxzy.core

# Build the core library
dotnet build src/Fluxzy.Core

# Build the packet capture extension
dotnet build src/Fluxzy.Core.Pcap
```


## 📊 Benchmarking

Throughput is tracked with [BenchmarkDotNet](https://benchmarkdotnet.org/) under `test/Fluxzy.Benchmarks`. The `ProxyThroughputBenchmark` drives 56 concurrent HTTPS requests against a local Kestrel server (over loopback) and reports per-request mean latency, requests per second, and real wire bandwidth. Each scenario is run twice: once straight to Kestrel (baseline) and once routed through Fluxzy via SOCKS5. The benchmark process runs on server GC, and in HTTP/1.1 scenarios the server does not advertise h2, so both legs of the proxied path stay on HTTP/1.1.

```bash
# Quick run (10 warmup + 10 iterations, ~2 minutes)
bash benchmark-throughput.sh --short

# Full run (default BenchmarkDotNet job)
bash benchmark-throughput.sh
```

### Sample results

Reference numbers from a Ryzen 9 7950X3D on Linux, .NET 10, loopback. Use them to compare relative cost; absolute values will differ on your hardware.

| Scenario               | Direct to Kestrel       | Through Fluxzy proxy   |
|------------------------|------------------------:|-----------------------:|
| HTTP/1.1, empty body   | 246k req/s, 45 MiB/s    | 124k req/s, 23 MiB/s   |
| HTTP/1.1, 8 KB body    | 171k req/s, 1.34 GiB/s  | 83k req/s, 671 MiB/s   |
| HTTP/2, empty body     | 257k req/s, 22 MiB/s    | 158k req/s, 15 MiB/s   |
| HTTP/2, 8 KB body      | 78k req/s, 622 MiB/s    | 64k req/s, 508 MiB/s   |

The "Direct to Kestrel" column is the upper bound of what the test client + Kestrel can achieve without a proxy in the path. The "Through Fluxzy proxy" column shows the same workload after the SOCKS5 + MITM hop, so the gap between the two columns is the cost the proxy adds.

## 📬 Contact 

- Use github issues for bug reports and feature requests
- Mail to **project@fluxzy.io** for inquiries
