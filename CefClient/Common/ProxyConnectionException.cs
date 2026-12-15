using System;
using CefSharp;

namespace CefClient.Common
{
    internal sealed class ProxyConnectionException : Exception
    {
        internal ProxyConnectionException(string message) : base(message) { }
        internal static bool IsProxyError(CefErrorCode error)
        {
            // Chromium errors specifically describing proxy negotiation/connection.
            switch ((int)error)
            {
                case -111: case -115: case -120: case -121: case -127: case -130: case -131: case -136: return true;
                default: return false;
            }
        }
    }
}
