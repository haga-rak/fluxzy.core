// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading.Tasks;
using Fluxzy.Clients;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Utils.ProcessTracking;
using Fluxzy.Writers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fluxzy.Core
{
    internal class ProxyRuntimeSetting
    {
        private volatile PartitionedRules? _partitionedRules;
        private readonly object _ruleUpdateLock = new object();

        private ProxyRuntimeSetting()
        {
            ArchiveWriter = new EventOnlyArchiveWriter();
            StartupSetting = new FluxzySetting();
            ExecutionContext = null!;
            CertificateValidationCallback = null!;
            ActionMapping = new SetUserAgentActionMapping(null);
            LoggerFactory = NullLoggerFactory.Instance;
        }

        public ProxyRuntimeSetting(
            FluxzySetting startupSetting,
            ProxyExecutionContext executionContext,
            ITcpConnectionProvider tcpConnectionProvider,
            RealtimeArchiveWriter archiveWriter,
            IIdProvider idProvider,
            IUserAgentInfoProvider? userAgentProvider,
            ILoggerFactory? loggerFactory = null,
            Guid proxyInstanceId = default)
        {
            ExecutionContext = null!;
            CertificateValidationCallback = null!;
            StartupSetting = startupSetting;
            ExecutionContext = executionContext;
            TcpConnectionProvider = tcpConnectionProvider;
            ArchiveWriter = archiveWriter;
            IdProvider = idProvider;
            UserAgentProvider = userAgentProvider;
            ConcurrentConnection = startupSetting.ConnectionPerHost;
            ExpectContinueTimeout = startupSetting.ExpectContinueTimeout;
            ConnectionTimeout = startupSetting.ConnectionTimeout;
            ResponseHeaderTimeout = startupSetting.ResponseHeaderTimeout;
            ResponseBodyIdleTimeout = startupSetting.ResponseBodyIdleTimeout;
            MaxPinnedConnectionsPerDownstream = startupSetting.MaxPinnedConnectionsPerDownstream;
            ActionMapping = new SetUserAgentActionMapping(startupSetting.UserAgentActionConfigurationFile);
            LoggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
            ProxyInstanceId = proxyInstanceId;
        }

        internal static ProxyRuntimeSetting CreateDefault => new() {
            ArchiveWriter = new EventOnlyArchiveWriter()
        };

        public FluxzySetting StartupSetting { get; }

        public ProxyExecutionContext? ExecutionContext { get; }

        public ITcpConnectionProvider TcpConnectionProvider { get; set; } = ITcpConnectionProvider.Default;

        public RealtimeArchiveWriter ArchiveWriter { get; set; }

        public SetUserAgentActionMapping ActionMapping { get; }

        /// <summary>
        ///     Process to validate the remote certificate
        /// </summary>
        public RemoteCertificateValidationCallback CertificateValidationCallback { get; set; }

        /// <summary>
        ///     Optional callback applied to every upstream socket before it connects.
        /// </summary>
        public ConfigureUpstreamSocket? ConfigureUpstreamSocket { get; set; }

        /// <summary>
        ///     Resolves the originating process for a downstream connection when process tracking is enabled.
        ///     Defaults to a local OS TCP table lookup.
        /// </summary>
        public IProcessInfoResolver ProcessInfoResolver { get; set; } = new LocalTcpTableProcessResolver();

        /// <summary>
        /// </summary>
        public int ConcurrentConnection { get; set; } = 16;

        public int TimeOutSecondsUnusedConnection { get; set; } = 4;

        /// <summary>
        ///     Maximum request body size retained in memory while it is sent on a recycled
        ///     HTTP/1.1 connection, so the request can be replayed on a fresh connection when
        ///     the recycled one turns out to be dead. Larger bodies are not replayable.
        /// </summary>
        public int RequestBodyReplayLimit { get; set; } = 256 * 1024;

        /// <summary>
        ///     Maximum number of distinct authorities a single downstream connection may pin an
        ///     upstream connection for (connection-oriented auth). Bounds the sockets a client can
        ///     hold by sending NTLM/Negotiate credentials to many hosts. Extra authorities fall
        ///     back to the shared pool instead of pinning.
        /// </summary>
        public int MaxPinnedConnectionsPerDownstream { get; set; } = 64;

        /// <summary>
        ///     Maximum time fluxzy waits for an upstream `100 Continue` (or a
        ///     final response) before falling back to sending the request body.
        ///     Matches .NET's default `Expect100ContinueTimeout` of 1 second.
        /// </summary>
        public TimeSpan ExpectContinueTimeout { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>
        ///     Maximum time to fully establish an upstream connection (TCP connect,
        ///     upstream proxy CONNECT, TLS handshake). Non-positive or infinite disables it.
        /// </summary>
        public TimeSpan ConnectionTimeout { get; set; } = TimeSpan.FromSeconds(45);

        /// <summary>
        ///     Maximum time to wait for the upstream response header after the request has
        ///     been fully sent. Non-positive or infinite disables the timeout.
        /// </summary>
        public TimeSpan ResponseHeaderTimeout { get; set; } = TimeSpan.FromSeconds(100);

        /// <summary>
        ///     Maximum time between two successive upstream response body reads.
        ///     Non-positive or infinite disables the timeout (the default).
        /// </summary>
        public TimeSpan ResponseBodyIdleTimeout { get; set; } = TimeSpan.Zero;

        public IIdProvider IdProvider { get; set; } = new FromIndexIdProvider(0, 0);

        public IUserAgentInfoProvider? UserAgentProvider { get; }

        public ILoggerFactory LoggerFactory { get; }

        public ILogger<T> GetLogger<T>() => LoggerFactory.CreateLogger<T>();

        public VariableContext VariableContext { get; } = new();

        public HashSet<IPEndPoint> EndPoints { get; set; } = new();

        public int ProxyListenPort { get; set; }

        public Guid ProxyInstanceId { get; }

        /// <summary>
        ///     Whether the ClientHello of the clients is needed, and how early: by the active
        ///     rules, which are followed when they are updated at runtime, or because the setting
        ///     asks for the fingerprint of every client.
        /// </summary>
        public ClientHelloCaptureMode ClientHelloCapture
        {
            get
            {
                var mode = _partitionedRules?.ClientHelloCapture ?? ClientHelloCaptureMode.None;

                // The handshake is the cheapest place to read it, and early enough for the archive.
                if (mode == ClientHelloCaptureMode.None && StartupSetting.CollectTlsClientFingerprint)
                    return ClientHelloCaptureMode.InHandshake;

                return mode;
            }
        }

        /// <summary>
        ///     Whether an active rule reads the HTTP/2 fingerprint of the clients. Rules updated
        ///     at runtime are followed. HTTP/2 is then offered to clients without the ServeH2
        ///     option.
        /// </summary>
        public bool RulesReadClientH2Fingerprint => _partitionedRules?.ReadsClientH2Fingerprint ?? false;

        /// <summary>
        ///     Whether the HTTP/2 fingerprint of a client that speaks HTTP/2 is collected: because
        ///     a rule reads it, or because the setting asks for the fingerprint of every client.
        /// </summary>
        public bool CollectClientH2Fingerprint =>
            RulesReadClientH2Fingerprint || StartupSetting.CollectTlsClientFingerprint;

        public ProxyConfiguration?  GetInternalProxyAuthentication()
        {
            var preferredEndPoint = EndPoints
                .OrderByDescending(r => r.Address.AddressFamily == AddressFamily.InterNetwork)
                .ThenByDescending(r => Equals(r.Address, IPAddress.Any) || Equals(r.Address, IPAddress.IPv6Any))
                .FirstOrDefault();

            if (preferredEndPoint == null)
                return null; 

            var preferredAddress = preferredEndPoint.Address.Equals(IPAddress.Any)
                ? IPAddress.Loopback
                : (preferredEndPoint.Address.Equals(IPAddress.IPv6Any) ? IPAddress.IPv6Loopback
                    : preferredEndPoint.Address);
            
            var validEndPoint = new IPEndPoint(preferredAddress, preferredEndPoint.Port);

            var credentials = StartupSetting.ProxyAuthentication == null ? 
                null : new NetworkCredential(
                    StartupSetting.ProxyAuthentication.Username,
                    StartupSetting.ProxyAuthentication.Password);

            var proxyConfiguration = new ProxyConfiguration(
                validEndPoint.Address.ToString(), validEndPoint.Port, credentials);

            return proxyConfiguration;
        }

        public void Init()
        {
            var activeRules = StartupSetting.AlterationRules
                                            .Concat(StartupSetting.FixedRules())
                                            .ToList();

            var startupContext = new StartupContext(StartupSetting, VariableContext, ArchiveWriter);

            foreach (var rule in activeRules) {
                rule.Action.Init(startupContext);
                rule.Filter.Init(startupContext);
            }

            if (_partitionedRules == null) {
                _partitionedRules = new PartitionedRules(activeRules.AsReadOnly());
            }
        }

        /// <summary>
        /// Updates the active alteration rules at runtime. Thread-safe.
        /// Fixed rules (skip SSL, CA mount, welcome page) are automatically included.
        /// </summary>
        /// <param name="newAlterationRules">New alteration rules to apply</param>
        /// <exception cref="InvalidOperationException">If Init() not called yet</exception>
        /// <exception cref="RuleInitializationException">If rule initialization fails</exception>
        public void UpdateRules(IEnumerable<Rule> newAlterationRules)
        {
            if (_partitionedRules == null) {
                throw new InvalidOperationException("Rules not initialized. Call Init() first.");
            }

            lock (_ruleUpdateLock) {
                try {
                    // Combine new alteration rules with fixed rules
                    var activeRules = newAlterationRules
                                        .Concat(StartupSetting.FixedRules())
                                        .ToList();

                    var startupContext = new StartupContext(StartupSetting, VariableContext, ArchiveWriter);

                    // Initialize all new rules
                    foreach (var rule in activeRules) {
                        rule.Action.Init(startupContext);
                        rule.Filter.Init(startupContext);
                    }

                    // Atomic swap - thread-safe visibility
                    var newPartitioned = new PartitionedRules(activeRules.AsReadOnly());
                    System.Threading.Interlocked.Exchange(ref _partitionedRules, newPartitioned);
                }
                catch (Exception ex) {
                    throw new RuleInitializationException("Failed to update rules: " + ex.Message, ex);
                }
            }
        }

        /// <summary>
        /// Gets current alteration rules (excluding fixed rules).
        /// </summary>
        public IReadOnlyCollection<Rule> GetCurrentAlterationRules()
        {
            var current = _partitionedRules;

            if (current == null) {
                return Array.Empty<Rule>();
            }

            // Identify fixed rules by action type
            var fixedRuleActions = StartupSetting.FixedRules()
                                                 .Select(r => r.Action.GetType())
                                                 .ToHashSet();

            return current.AllRules
                .Where(r => !fixedRuleActions.Contains(r.Action.GetType()))
                .ToList()
                .AsReadOnly();
        }

        public async ValueTask<ExchangeContext> EnforceRules(
            ExchangeContext context, FilterScope filterScope,
            Connection? connection = null, Exchange? exchange = null)
        {
            try {
                var rules = _partitionedRules!.GetRulesForScope(filterScope);

                foreach (var rule in rules)
                {
                    await rule.Enforce(
                        context, exchange, connection, filterScope,
                        ExecutionContext?.BreakPointManager!).ConfigureAwait(false);
                }

                if (exchange?.RunInLiveEdit ?? false) {
                    var breakPointAction = new BreakPointAction();
                    var rule = new Rule(breakPointAction, AnyFilter.Default);

                    await rule.Enforce(context, exchange, connection, filterScope,
                        ExecutionContext?.BreakPointManager!).ConfigureAwait(false);
                }
            }
            catch (Exception e) {
                if (e is RuleExecutionFailureException) {
                    throw;
                }

                throw new RuleExecutionFailureException("Error while evaluating rules: " + e.Message, e);
            }

            return context;
        }
    }
}
