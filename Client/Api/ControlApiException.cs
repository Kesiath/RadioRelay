using System;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// Carries a machine-readable failure back to the calling program. Anything
    /// thrown as one of these is a caller mistake or a temporarily unavailable
    /// client, never an internal fault.
    /// </summary>
    public sealed class ControlApiException : Exception
    {
        /// <summary>Message could not be parsed as a control request.</summary>
        public const string InvalidMessageCode = "invalid_message";

        /// <summary>Command name is not in the catalog.</summary>
        public const string UnknownCommandCode = "unknown_command";

        /// <summary>Parameters were missing, malformed, or out of range.</summary>
        public const string InvalidParamsCode = "invalid_params";

        /// <summary>A token is configured and this session has not presented it.</summary>
        public const string UnauthorizedCode = "unauthorized";

        /// <summary>The client is shutting down or the control surface is not ready.</summary>
        public const string UnavailableCode = "unavailable";

        /// <summary>The command was understood but the client could not carry it out.</summary>
        public const string FailedCode = "failed";

        public ControlApiException(string code, string message) : base(message)
        {
            Code = code;
        }

        public string Code { get; }

        public static ControlApiException InvalidParams(string message) => new(InvalidParamsCode, message);

        public static ControlApiException Unavailable(string message) => new(UnavailableCode, message);

        public static ControlApiException Failed(string message) => new(FailedCode, message);
    }
}
