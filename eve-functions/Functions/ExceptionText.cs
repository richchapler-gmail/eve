using System;

namespace maas.Functions;

// An exception as one short line for a function's JSON report: the type, then the message.
public static class ExceptionText
{
    public static string Of(Exception exception) => $"{exception.GetType().Name}: {exception.Message}";
}
