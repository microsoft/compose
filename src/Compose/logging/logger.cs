////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      logger.cs
//
//  Abstract:
//      Logging verbosity levels and filtering.
//

using Microsoft.Extensions.Logging;

namespace Compose.Logging
{
    /// <summary>
    /// The level of verbosity used during logging.
    /// </summary>
    public enum VerbosityLevel
    {
        /// <summary>
        /// Discards any log messages.
        /// </summary>
        None = 0,

        /// <summary>
        /// Logs error messages that are not recoverable.
        /// </summary>
        Error,

        /// <summary>
        /// Logs warnings highlighting an abnormal or unexpected event.
        /// </summary>
        Warning,

        /// <summary>
        /// Logs informational messages.
        /// </summary>
        Info,

        /// <summary>
        /// Logs messages that are useful for debugging.
        /// </summary>
        Debug,

        /// <summary>
        /// Logs the most detailed messages.
        /// </summary>
        Exhaustive
    }

    /// <summary>
    /// Extensions for logging operations.
    /// </summary>
    public static class LoggingExtensions
    {
        /// <summary>
        /// Checks if the specified log level can be logged.
        /// </summary>
        public static bool IsVerbose(this VerbosityLevel verbosity, LogLevel logLevel) => verbosity switch {
            VerbosityLevel.None => logLevel >= LogLevel.Critical,
            VerbosityLevel.Error => logLevel >= LogLevel.Error,
            VerbosityLevel.Warning => logLevel >= LogLevel.Warning,
            VerbosityLevel.Info => logLevel >= LogLevel.Information,
            VerbosityLevel.Debug => logLevel >= LogLevel.Debug,
            VerbosityLevel.Exhaustive => true,
            _ => false
        };
    }
}
