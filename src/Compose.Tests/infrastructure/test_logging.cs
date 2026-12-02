////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      test_logging.cs
//
//  Abstract:
//      Test logger implementation that writes messages to output.
//

using System;
using System.IO;
using Compose.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Compose.Tests
{
    /// <summary>
    /// Logger that writes messages to a <see cref="TextWriter"/>.
    /// </summary>
    public sealed class TestOutputLogger : ILogger
    {
        /// <summary>
        /// The text writer for output.
        /// </summary>
        private readonly TextWriter writer;

        /// <summary>
        /// The verbosity level for the logger.
        /// </summary>
        private readonly VerbosityLevel verbosityLevel;

        /// <summary>
        /// Initializes a new instance of the <see cref="TestOutputLogger"/> class.
        /// </summary>
        /// <param name="writer">The text writer for output.</param>
        /// <param name="verbosityLevel">The verbosity level for the logger.</param>
        public TestOutputLogger(
            TextWriter writer,
            VerbosityLevel verbosityLevel = VerbosityLevel.Debug)
        {
            ArgumentNullException.ThrowIfNull(writer, nameof(writer));
            this.writer = writer;
            this.verbosityLevel = verbosityLevel;
        }

        /// <inheritdoc/>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
            Func<TState, Exception, string> formatter)
        {
            if (IsEnabled(logLevel) && formatter is not null) {
                writer.WriteLine($"[{logLevel}]: {formatter(state, exception)}");
            }
        }

        /// <inheritdoc/>
        public IDisposable BeginScope<TState>(TState state) where TState : notnull =>
            NullLogger.Instance.BeginScope(state);

        /// <inheritdoc/>
        public bool IsEnabled(LogLevel logLevel) => verbosityLevel.IsVerbose(logLevel);
    }
}
