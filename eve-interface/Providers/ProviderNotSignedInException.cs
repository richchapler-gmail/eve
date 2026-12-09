using System;

namespace maas.Providers;

// A call that failed only because nobody is signed in, shown on its own without the "that turn failed" framing.
// The message is the whole payload and detail goes to the log; it is provider-neutral so any provider can reuse it.
public sealed class ProviderNotSignedInException : InvalidOperationException
{
    public ProviderNotSignedInException(string message)
        : base(message)
    {
    }
}
