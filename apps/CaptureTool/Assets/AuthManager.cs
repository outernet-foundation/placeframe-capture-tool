using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using FofX;
using FofX.Stateful;
using Outernet.Logging;
using Placeframe.Auth;
using Placeframe.Core;
using PlaceframeApiClient.Api;
using PlaceframeApiClient.Client;
using PlaceframeApiClient.Model;
using UnityEngine;

namespace Placeframe.Client
{
    public static class AuthManager
    {
        public static HttpMessageHandler HttpMessageHandler { get; private set; }

        private static TaskHandle _connectTask = TaskHandle.Complete;
        private static TaskHandle _loginTask = TaskHandle.Complete;
        private static IDisposable _connectSubscription;
        private static IDisposable _loginSubscription;

        // finite bound: an unreachable host must surface as a connect error, not hang the Connect button
        private static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(15);

        public static void Initialize()
        {
            _connectSubscription = App.state.connectRequested.SubscribeOperations(HandleConnectRequestedChanged);
            _loginSubscription = App.state.loginRequested.SubscribeOperations(HandleLoginRequestedChanged);
        }

        public static void Shutdown()
        {
            _connectSubscription?.Dispose();
            _loginSubscription?.Dispose();
            _connectSubscription = null;
            _loginSubscription = null;
            _connectTask.Cancel();
            _loginTask.Cancel();
        }

        private static HttpMessageHandler CreateTransportHandler() =>
            new LoggingHttpHandler
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                InnerHandler = new AndroidInternetHttpHandler(),
#else
                InnerHandler = new ProgressReportingHttpHandler(),
#endif
            };

        private static void HandleConnectRequestedChanged(IReadOnlyList<IStateOperation> args)
        {
            _connectTask.Cancel();

            if (!App.state.connectRequested.value)
                return;

            _connectTask = TaskHandle.Execute(token => Connect(App.state.settings.apiUrl.value, token));
        }

        private static async UniTask Connect(string apiUrl, CancellationToken cancellationToken = default)
        {
            App.ExecuteTransaction(new SetAuthStatusAction(AuthStatus.Connecting));

            ServerInfo serverInfo;
            try
            {
                serverInfo = await Discover(apiUrl, cancellationToken);
            }
            catch (Exception exception)
            {
                if (cancellationToken.IsCancellationRequested)
                    return;

                Log.Error(LogGroup.Auth, exception, "connect to {ApiUrl} failed", apiUrl);
                App.ExecuteTransaction(new SetAuthStatusAction(AuthStatus.Error, DescribeDiscoveryFailure(exception)));
                return;
            }

            await UniTask.SwitchToMainThread(cancellationToken: cancellationToken);
            App.state.serverInfo.value = serverInfo;
            App.ExecuteTransaction(new SetAuthStatusAction(AuthStatus.Connected));

            if (serverInfo.AuthMode == ServerInfo.AuthModeEnum.Disabled)
                App.state.loginRequested.value = true;
        }

        // unauthenticated /server-info: auth mode, token endpoint, and client id come from the server
        private static async UniTask<ServerInfo> Discover(string apiUrl, CancellationToken cancellationToken)
        {
            var api = new DefaultApi(
                new HttpClient(CreateTransportHandler())
                {
                    BaseAddress = new Uri(apiUrl),
                    Timeout = DiscoveryTimeout,
                },
                new Configuration { BasePath = apiUrl, Timeout = DiscoveryTimeout }
            );

            return await api.GetServerInfoAsync(cancellationToken).AsUniTask();
        }

        private static void HandleLoginRequestedChanged(IReadOnlyList<IStateOperation> args)
        {
            _loginTask.Cancel();

            if (!App.state.loginRequested.value)
                return;

            _loginTask = TaskHandle.Execute(token => LogIn(
                App.state.settings.apiUrl.value,
                App.state.serverInfo.value,
                App.state.settings.username.value,
                App.state.settings.password.value,
                token
            ));
        }

        private static async UniTask LogIn(string apiUrl, ServerInfo serverInfo, string username, string password, CancellationToken cancellationToken = default)
        {
            App.ExecuteTransaction(new SetAuthStatusAction(AuthStatus.LoggingIn));

            DelegatingHandler authHandler;
            if (serverInfo.AuthMode == ServerInfo.AuthModeEnum.Keycloak)
            {
                var tokenServerHandler = new TokenServerHttpHandler(
                    message => Log.Info(LogGroup.Auth, message),
                    message => Log.Warn(LogGroup.Auth, message),
                    message => Log.Error(LogGroup.Auth, message),
                    CreateTransportHandler()
                )
                {
                    InnerHandler = CreateTransportHandler()
                };

                try
                {
                    await tokenServerHandler.Login(serverInfo.TokenUrl, serverInfo.Audience, username, password);
                }
                catch (Exception exc) when (exc is not TaskCanceledException)
                {
                    App.ExecuteTransaction(new SetAuthStatusAction(AuthStatus.Error, exc.Message));
                    return;
                }

                authHandler = tokenServerHandler;
            }
            else
            {
                authHandler = new AnonymousIdentityHttpHandler(SystemInfo.deviceUniqueIdentifier)
                {
                    InnerHandler = CreateTransportHandler()
                };
            }

            HttpMessageHandler = authHandler;

            Logger<LogGroup>.EnableLoki(apiUrl, authHandler);

            await UniTask.SwitchToMainThread(cancellationToken: cancellationToken);
            App.state.authStatus.value = AuthStatus.LoggedIn;
        }

        private static string DescribeDiscoveryFailure(Exception exception)
        {
            if (exception is UriFormatException)
                return "That doesn't look like a valid URL.";

            if (exception is PlaceframeApiClient.Client.ApiException apiException)
            {
                // ErrorContent is set only when a real HTTP error status came back (wrong host, proxy interstitial, too-old server)
                if (apiException.ErrorContent is string errorBody)
                {
                    string detail = errorBody.Length > 200 ? errorBody[..200] : errorBody;
                    return $"This doesn't look like a Placeframe server — it answered HTTP {apiException.ErrorCode}: {detail}";
                }

                // 2xx whose body failed to deserialize: generated client wraps it as ApiException(500, message), null ErrorContent
                return $"The server answered, but its reply couldn't be read: {apiException.Message}";
            }

            // Transport failures (connection refused, DNS, timeout) — nothing answered at all.
            return $"Couldn't reach a backend at this URL: {exception.Message}";
        }
    }
}
