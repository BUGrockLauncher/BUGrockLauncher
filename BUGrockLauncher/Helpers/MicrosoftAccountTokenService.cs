using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Foundation;
using Windows.Security.Authentication.Web.Core;
using Windows.Security.Credentials;
using WinRT;

namespace BUGrockLauncher.Helpers
{
    public sealed class MicrosoftAccountTokenException : Exception
    {
        public WebTokenRequestStatus? ProviderStatus { get; }

        public MicrosoftAccountTokenException(string message, int hresult = unchecked((int)0x80040200), WebTokenRequestStatus? providerStatus = null)
            : base(message)
        {
            HResult = hresult;
            ProviderStatus = providerStatus;
        }
    }

    public static class MicrosoftAccountTokenService
    {
        private const string TokenBrokerClassName = "Windows.Internal.Security.Authentication.Web.TokenBrokerInternal";
        private const string ConsumerProviderUrl = "https://login.microsoft.com";
        private const string ConsumerAuthority = "consumers";
        private const string UpdateScope = "service::dcat.update.microsoft.com::MBI_SSL";
        private const string StoreClientId = "{28520974-CE92-4F36-A219-3F255AF7E61E}";

        // Windows.Internal.Security.Authentication.Web.ITokenBrokerInternalStatics
        private static readonly Guid IidTokenBrokerInternalStatics = new("07650a66-66ea-489d-aa90-0dabc75f3567");
        private const int FindAllAccountsAsyncVtableSlot = 12;

        [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

        [DllImport("combase.dll", ExactSpelling = true)]
        private static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("combase.dll", ExactSpelling = true)]
        private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

        public static string AcquireWindowsUpdateTicket()
        {
            IReadOnlyList<WebAccount> accounts = EnumerateSystemWebAccounts();
            if (accounts == null || accounts.Count == 0)
            {
                throw new MicrosoftAccountTokenException("No signed-in Microsoft account was found on this Windows device.");
            }

            WebAccount primaryAccount = accounts[0];
            WebAccountProvider? provider = WebAuthenticationCoreManager
                .FindAccountProviderAsync(ConsumerProviderUrl, ConsumerAuthority)
                .AsTask()
                .GetAwaiter()
                .GetResult();

            if (provider == null)
            {
                throw new MicrosoftAccountTokenException(
                    "Microsoft / Xbox Live account services are currently unavailable.",
                    unchecked((int)0x80040400) | (int)WebTokenRequestStatus.AccountProviderNotAvailable,
                    WebTokenRequestStatus.AccountProviderNotAvailable);
            }

            var tokenRequest = new WebTokenRequest(provider, UpdateScope, StoreClientId);
            WebTokenRequestResult tokenResult = WebAuthenticationCoreManager
                .GetTokenSilentlyAsync(tokenRequest, primaryAccount)
                .AsTask()
                .GetAwaiter()
                .GetResult();

            if (tokenResult.ResponseStatus != WebTokenRequestStatus.Success)
            {
                throw new MicrosoftAccountTokenException(
                    DescribeTokenFailure(tokenResult.ResponseStatus),
                    unchecked((int)0x80040400) | (int)tokenResult.ResponseStatus,
                    tokenResult.ResponseStatus);
            }

            if (tokenResult.ResponseData == null || tokenResult.ResponseData.Count == 0 ||
                string.IsNullOrEmpty(tokenResult.ResponseData[0].Token))
            {
                throw new MicrosoftAccountTokenException(
                    "Microsoft account provider returned an empty authorization ticket.",
                    unchecked((int)0x80040400) | (int)WebTokenRequestStatus.ProviderError,
                    WebTokenRequestStatus.ProviderError);
            }

            byte[] utf16Bytes = Encoding.Unicode.GetBytes(tokenResult.ResponseData[0].Token);
            return Convert.ToBase64String(utf16Bytes);
        }

        private static unsafe IReadOnlyList<WebAccount> EnumerateSystemWebAccounts()
        {
            IntPtr hClassName = IntPtr.Zero;
            IntPtr factoryPtr = IntPtr.Zero;
            IntPtr asyncOpPtr = IntPtr.Zero;

            try
            {
                int hr = WindowsCreateString(TokenBrokerClassName, (uint)TokenBrokerClassName.Length, out hClassName);
                Marshal.ThrowExceptionForHR(hr);

                Guid iid = IidTokenBrokerInternalStatics;
                hr = RoGetActivationFactory(hClassName, ref iid, out factoryPtr);
                Marshal.ThrowExceptionForHR(hr);

                IntPtr* vtable = *(IntPtr**)factoryPtr;
                var findAllAccountsAsync = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtable[FindAllAccountsAsyncVtableSlot];

                hr = findAllAccountsAsync(factoryPtr, out asyncOpPtr);
                Marshal.ThrowExceptionForHR(hr);

                var asyncOp = MarshalInterface<IAsyncOperation<IReadOnlyList<WebAccount>>>.FromAbi(asyncOpPtr);
                return asyncOp.AsTask().GetAwaiter().GetResult();
            }
            finally
            {
                if (asyncOpPtr != IntPtr.Zero) Marshal.Release(asyncOpPtr);
                if (factoryPtr != IntPtr.Zero) Marshal.Release(factoryPtr);
                if (hClassName != IntPtr.Zero) WindowsDeleteString(hClassName);
            }
        }

        private static string DescribeTokenFailure(WebTokenRequestStatus status) => status switch
        {
            WebTokenRequestStatus.AccountProviderNotAvailable => "Xbox Live / Microsoft account services are currently unavailable.",
            WebTokenRequestStatus.UserInteractionRequired => "Interactive Microsoft Store sign-in is required on this device.",
            WebTokenRequestStatus.UserCancel => "Microsoft account sign-in was cancelled.",
            WebTokenRequestStatus.AccountSwitch => "Microsoft account switch was requested by Windows.",
            WebTokenRequestStatus.ProviderError => "Microsoft account provider encountered an error.",
            _ => $"Failed to obtain Microsoft account ticket ({status})."
        };
    }
}
