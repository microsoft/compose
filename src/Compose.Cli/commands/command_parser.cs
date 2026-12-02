////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      command_parser.cs
//
//  Abstract:
//      CLI command parser, base classes, and help renderer
//      for the Compose command-line interface.
//

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Compose.Utils;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using static Compose.Logging.ConsoleRenderer;

namespace Compose.Cli
{
    /// <summary>
    /// Marks a property as a positional command-line argument.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class CommandArgumentAttribute : Attribute
    {
        /// <summary>
        /// Position index (0-based).
        /// </summary>
        public int Position { get; }

        /// <summary>
        /// Display template shown in help.
        /// </summary>
        public string Template { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="CommandArgumentAttribute"/> class.
        /// </summary>
        public CommandArgumentAttribute(int position, string template)
        {
            Position = position;
            Template = template;
        }
    }

    /// <summary>
    /// Marks a property as a named command-line option.
    /// The template uses the format "-short|--long &lt;VALUE_NAME&gt;" where aliases are
    /// separated by <c>|</c> and the optional value placeholder is in angle brackets.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class CommandOptionAttribute : Attribute
    {
        /// <summary>
        /// The raw template string, e.g. "-m|--models &lt;FILE&gt;".
        /// </summary>
        public string Template { get; }

        /// <summary>
        /// The exact aliases declared by the template (e.g. ["-m", "--models"]).
        /// Aliases are accepted verbatim: no single- or double-dash variant is inferred.
        /// </summary>
        public string[] Names { get; }

        /// <summary>
        /// The value placeholder (e.g. "FILE"), or null for boolean flags.
        /// </summary>
        public string ValueName { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="CommandOptionAttribute"/> class.
        /// </summary>
        public CommandOptionAttribute(string template)
        {
            Template = template;
            var parts = template.Split(' ', 2);
            var namePart = parts[0];
            ValueName = parts.Length > 1 ? parts[1].Trim('<', '>', ' ') : null;
            Names = [.. namePart.Split('|').Select(name => name.Trim())];
        }
    }

    /// <summary>
    /// Base class for all command settings. Override <see cref="Validate"/> to add custom validation.
    /// </summary>
    public abstract class CommandSettings
    {
        /// <summary>
        /// Validates the settings after parsing and returns a typed usage error, or null on success.
        /// </summary>
        /// <remarks>
        /// A non-null result is treated as a usage error (exit code 2). Each failure carries a
        /// meaningful error code, category, and optional suggestion.
        /// </remarks>
        /// <param name="logger">Logger available for printing warnings or info during validation.</param>
        internal virtual CommandError Validate(ILogger logger) => null;
    }

    /// <summary>
    /// Base class for async CLI commands.
    /// </summary>
    /// <typeparam name="TSettings">The settings type for this command.</typeparam>
    public abstract class AsyncCommand<TSettings>
        where TSettings : CommandSettings, new()
    {
        /// <summary>
        /// Executes the command.
        /// </summary>
        /// <param name="settings">The parsed and validated settings.</param>
        /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
        /// <returns>Exit code (0 for success).</returns>
        public abstract Task<int> ExecuteAsync(TSettings settings, CancellationToken cancellationToken);

    }

    /// <summary>
    /// Error categories that determine the process exit code.
    /// </summary>
    internal enum CommandErrorCategory
    {
        /// <summary>
        /// Command-path resolution, parsing, settings validation, or semantic usage failure. Exits 2.
        /// </summary>
        Usage = 2,

        /// <summary>
        /// Operational I/O, state, service, or execution failure. Exits 1.
        /// </summary>
        Operational = 1
    }

    /// <summary>
    /// One typed CLI error carrying an explicit category and exit code.
    /// </summary>
    internal sealed record CommandError(
        string Code,
        string Message,
        string Suggestion = null,
        bool Retryable = false,
        CommandErrorCategory Category = CommandErrorCategory.Usage,
        Exception Exception = null)
    {
        /// <summary>
        /// Process exit code implied by the error category.
        /// </summary>
        public int ExitCode => (int)Category;
    }

    /// <summary>
    /// Writes CLI errors as a structured JSON envelope on stderr or as readable text on stderr.
    /// </summary>
    internal static class CommandErrorWriter
    {
        /// <summary>
        /// JSON options for indented structured error envelopes.
        /// </summary>
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>
        /// JSON options for compact one-line structured error records.
        /// </summary>
        private static readonly JsonSerializerOptions CompactJsonOptions = new(JsonSerializerDefaults.Web) {
            WriteIndented = false,
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>
        /// Writes one error and returns its exit code.
        /// </summary>
        /// <remarks>
        /// When <paramref name="compact"/> is set the error is serialized as one JSONL record so it
        /// joins the live event stream as a final line; otherwise it is one indented JSON document.
        /// </remarks>
        internal static int Write(
            ILogger logger,
            bool json,
            CommandError error,
            bool includeDiagnostics = false,
            bool compact = false)
        {
            if (json) {
                WriteStructured(error, includeDiagnostics, compact);
                return error.ExitCode;
            }
            if (error.Exception is not null && includeDiagnostics) {
                logger?.LogError(error.Exception, "{Message}", error.Message);
            }
            else {
                logger?.LogError("{Message}", error.Message);
            }
            if (!string.IsNullOrWhiteSpace(error.Suggestion)) {
                logger?.LogError("{Message}", error.Suggestion);
            }
            return error.ExitCode;
        }

        /// <summary>
        /// Writes one structured error envelope to stderr.
        /// </summary>
        /// <remarks>
        /// Debug diagnostics are limited to the stable exception type name. Exception messages,
        /// stack traces, argv, environment values, and configuration secrets are never serialized.
        /// </remarks>
        internal static void WriteStructured(CommandError error, bool includeDiagnostics = false, bool compact = false)
        {
            var payload = new {
                error = new {
                    code = error.Code,
                    message = error.Message,
                    suggestion = error.Suggestion,
                    retryable = error.Retryable,
                    diagnostics = includeDiagnostics && error.Exception is not null
                        ? new {
                            type = error.Exception.GetType().FullName
                        }
                        : null
                }
            };
            Console.Error.WriteLine(JsonSerializer.Serialize(payload, compact ? CompactJsonOptions : JsonOptions));
        }
    }

    /// <summary>
    /// Describes a registered command-tree node.
    /// </summary>
    internal abstract class CommandNodeRegistration
    {
        /// <summary>
        /// Command name.
        /// </summary>
        public string Name { get; init; }

        /// <summary>
        /// Command description.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Whether the command is hidden from help.
        /// </summary>
        public bool IsHidden { get; init; }
    }

    /// <summary>
    /// Describes a registered executable command.
    /// </summary>
    internal sealed class CommandRegistration : CommandNodeRegistration
    {
        /// <summary>
        /// Executable command type.
        /// </summary>
        public Type CommandType { get; init; }

        /// <summary>
        /// Parsed settings type.
        /// </summary>
        public Type SettingsType { get; init; }
    }

    /// <summary>
    /// Describes a registered command group.
    /// </summary>
    internal sealed class CommandGroupRegistration : CommandNodeRegistration
    {
        /// <summary>
        /// Registered command leaves.
        /// </summary>
        public List<CommandRegistration> Commands { get; } = [];

        /// <summary>
        /// Optional writer that appends domain guidance sections to the generated group help.
        /// </summary>
        public Action GroupHelpGuidance { get; set; }
    }

    /// <summary>
    /// Configures one nested command group.
    /// </summary>
    public sealed class CommandGroupConfiguration
    {
        private readonly CommandGroupRegistration registration;

        internal CommandGroupConfiguration(CommandGroupRegistration registration)
        {
            this.registration = registration;
        }

        /// <summary>
        /// Registers an executable command leaf.
        /// </summary>
        public CommandGroupConfiguration AddCommand<TCommand>(
            string name,
            string description,
            bool isHidden = false)
            where TCommand : class
        {
            ValidateCommandName(name);
            if (registration.Commands.Any(command =>
                command.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) {
                throw new InvalidOperationException($"Command '{name}' is already registered in group '{registration.Name}'.");
            }
            var commandType = typeof(TCommand);
            var settingsType = CommandAppConfiguration.FindSettingsType(commandType)
                ?? throw new InvalidOperationException(
                    $"Command '{commandType.Name}' must derive from AsyncCommand<TSettings>.");
            registration.Commands.Add(new CommandRegistration {
                Name = name,
                Description = description,
                IsHidden = isHidden,
                CommandType = commandType,
                SettingsType = settingsType
            });
            return this;
        }

        /// <summary>
        /// Registers a writer that appends domain guidance sections to the generated group help.
        /// </summary>
        public CommandGroupConfiguration SetGroupHelpGuidance(Action guidance)
        {
            registration.GroupHelpGuidance = guidance;
            return this;
        }

        /// <summary>
        /// Validates one command name.
        /// </summary>
        private static void ValidateCommandName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) {
                throw new ArgumentException("Command name cannot be empty.", nameof(name));
            }
        }
    }

    /// <summary>
    /// Configuration builder for <see cref="CommandApp"/>.
    /// </summary>
    public sealed class CommandAppConfiguration
    {
        internal string ApplicationName { get; private set; } = "compose";
        internal string ApplicationVersion { get; private set; }
        private Func<bool, ILogger> loggerFactory;
        private ILogger logger;
        internal List<CommandNodeRegistration> Commands { get; } = [];

        /// <summary>
        /// Sets the application name shown in help.
        /// </summary>
        public void SetApplicationName(string name) => ApplicationName = name;

        /// <summary>
        /// Sets the application version shown in help.
        /// </summary>
        public void SetApplicationVersion(string version) => ApplicationVersion = version;

        /// <summary>
        /// Sets a factory that builds the effective logger for a resolved debug state.
        /// </summary>
        /// <remarks>
        /// The parser calls <see cref="ApplyDebug"/> once it recognizes the global debug flag so
        /// the logger verbosity is decided by option metadata, not by a raw token search.
        /// </remarks>
        public void SetLoggerFactory(Func<bool, ILogger> factory)
        {
            loggerFactory = factory;
            logger = null;
        }

        /// <summary>
        /// Sets a fixed logger instance passed to command constructors and validation.
        /// </summary>
        public void SetLogger(ILogger logger)
        {
            this.logger = logger;
            loggerFactory = _ => logger;
        }

        /// <summary>
        /// The effective logger, created lazily at info verbosity until debug is applied.
        /// </summary>
        internal ILogger Logger => logger ??= loggerFactory?.Invoke(false);

        /// <summary>
        /// Rebuilds the effective logger for the recognized global debug state.
        /// </summary>
        internal void ApplyDebug(bool debug)
        {
            if (loggerFactory is not null) {
                logger = loggerFactory(debug);
            }
        }

        /// <summary>
        /// Registers a subcommand.
        /// </summary>
        public CommandAppConfiguration AddCommand<TCommand>(string name, string description)
            where TCommand : class
        {
            ValidateCommandName(name);
            EnsureUniqueRootCommand(name);
            var cmdType = typeof(TCommand);
            var settingsType = FindSettingsType(cmdType)
                ?? throw new InvalidOperationException(
                    $"Command '{cmdType.Name}' must derive from AsyncCommand<TSettings>.");
            Commands.Add(new CommandRegistration {
                Name = name,
                Description = description,
                CommandType = cmdType,
                SettingsType = settingsType,
            });
            return this;
        }

        /// <summary>
        /// Registers a nested command group.
        /// </summary>
        public CommandAppConfiguration AddGroup(
            string name,
            string description,
            Action<CommandGroupConfiguration> configure)
        {
            ValidateCommandName(name);
            EnsureUniqueRootCommand(name);
            var registration = new CommandGroupRegistration {
                Name = name,
                Description = description
            };
            configure(new CommandGroupConfiguration(registration));
            CommandParser.ValidateGroupOptions(
                registration.Commands.Select(command => command.SettingsType));
            Commands.Add(registration);
            return this;
        }

        /// <summary>
        /// Rejects duplicate root command names.
        /// </summary>
        private void EnsureUniqueRootCommand(string name)
        {
            if (Commands.Any(command =>
                command.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) {
                throw new InvalidOperationException($"Command '{name}' is already registered.");
            }
        }

        /// <summary>
        /// Validates one command name.
        /// </summary>
        private static void ValidateCommandName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) {
                throw new ArgumentException("Command name cannot be empty.", nameof(name));
            }
        }

        /// <summary>
        /// Finds the TSettings type for a given command type by walking up the inheritance hierarchy.
        /// </summary>
        internal static Type FindSettingsType(Type commandType)
        {
            var current = commandType;
            while (current is not null) {
                if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(AsyncCommand<>)) {
                    return current.GetGenericArguments()[0];
                }
                current = current.BaseType;
            }
            return null;
        }
    }

    /// <summary>
    /// Lightweight CLI application that routes subcommands to <see cref="AsyncCommand{TSettings}"/>
    /// implementations using a reflection-based, metadata-aware argument parser.
    /// </summary>
    public sealed class CommandApp
    {
        /// <summary>
        /// The configured command application settings.
        /// </summary>
        private CommandAppConfiguration configuration;

        /// <summary>
        /// The configured command application settings.
        /// </summary>
        internal CommandAppConfiguration Configuration => configuration;

        /// <summary>
        /// Configures the command app.
        /// </summary>
        public void Configure(Action<CommandAppConfiguration> configure)
        {
            configuration = new CommandAppConfiguration();
            configure(configuration);
        }

        /// <summary>
        /// Runs the command app with the given arguments.
        /// </summary>
        public async Task<int> RunAsync(string[] args)
        {
            configuration.ApplyDebug(CommandParser.DetectGlobalDebug(args));
            if (args.Length == 0) {
                HelpRenderer.PrintAppHelp(configuration);
                return 0;
            }
            var commandIndex = CommandParser.FindFirstPositional(args);
            var commandName = commandIndex >= 0 ? args[commandIndex] : null;
            var precedingArgs = commandIndex >= 0 ? args[..commandIndex] : args;
            if (CommandParser.ContainsHelpToken(precedingArgs)) {
                HelpRenderer.PrintAppHelp(configuration);
                return 0;
            }
            if (CommandParser.ContainsToken(precedingArgs, "--version")) {
                HelpRenderer.PrintVersion(configuration);
                return 0;
            }
            var registration = commandName is null
                ? null
                : configuration.Commands.Find(candidate =>
                    candidate.Name.Equals(commandName, StringComparison.OrdinalIgnoreCase));
            if (registration is CommandGroupRegistration group) {
                var groupArgs = RemoveAt(args, commandIndex);
                return await RunGroupAsync(group, groupArgs);
            }
            if (registration is CommandRegistration command) {
                var commandArgs = RemoveAt(args, commandIndex);
                return await RunRootCommandAsync(command, commandName, commandArgs);
            }
            if (commandName is null) {
                var rootError = CommandParser.ValidateRootOptions(precedingArgs);
                if (rootError is not null) {
                    return CommandErrorWriter.Write(
                        configuration.Logger, CommandParser.ContainsToken(args, "--json"), rootError);
                }
                HelpRenderer.PrintAppHelp(configuration);
                return 0;
            }
            var json = CommandParser.ContainsToken(args, "--json");
            return CommandErrorWriter.Write(configuration.Logger, json, new CommandError(
                "unknown_command",
                $"Unknown command '{commandName}'.",
                "Run `compose --help` to see available commands."));
        }

        /// <summary>
        /// Resolves and runs one nested command group.
        /// </summary>
        private async Task<int> RunGroupAsync(CommandGroupRegistration group, string[] args)
        {
            var visibleLeaves = group.Commands.Where(command => !command.IsHidden).ToList();
            var sharedOptions = CommandParser.GetSharedOptionMap(
                visibleLeaves.Select(command => command.SettingsType));
            var json = CommandParser.DetectFlag(args, sharedOptions, "Json");
            var resolution = CommandParser.ResolveGroup(args, sharedOptions, group.Commands);
            switch (resolution.Kind) {
            case CommandParser.GroupResolutionKind.GroupHelp:
                HelpRenderer.PrintGroupHelp(configuration, group);
                return 0;
            case CommandParser.GroupResolutionKind.LeafHelp:
                HelpRenderer.PrintCommandHelp(configuration, resolution.Leaf, $"{group.Name} {resolution.Leaf.Name}");
                return 0;
            case CommandParser.GroupResolutionKind.MissingCommand:
                return CommandErrorWriter.Write(configuration.Logger, json, new CommandError(
                    "missing_command",
                    $"{Capitalize(group.Name)} command is required.",
                    $"Run `compose {group.Name} --help` to see available commands."));
            case CommandParser.GroupResolutionKind.UnknownCommand:
                return CommandErrorWriter.Write(configuration.Logger, json, new CommandError(
                    "unknown_command",
                    $"Unknown {group.Name} command '{resolution.UnknownName}'.",
                    $"Run `compose {group.Name} --help` to see available commands."));
            case CommandParser.GroupResolutionKind.Error:
                return CommandErrorWriter.Write(configuration.Logger, json, resolution.Error);
            default:
                if (!CommandParser.TryParseLeaf(resolution.Leaf.SettingsType, resolution.LeafArgs,
                    out var settings, out var parseError)) {
                    return CommandErrorWriter.Write(configuration.Logger, json, parseError,
                        compact: CommandParser.DetectEventStream(resolution.Leaf.SettingsType, resolution.LeafArgs));
                }
                return await RunCommandAsync(resolution.Leaf, settings);
            }
        }

        /// <summary>
        /// Parses and runs one root executable command.
        /// </summary>
        private async Task<int> RunRootCommandAsync(CommandRegistration registration, string commandName, string[] args)
        {
            if (CommandParser.ContainsHelpToken(CommandParser.OptionScope(args))) {
                HelpRenderer.PrintCommandHelp(configuration, registration, commandName);
                return 0;
            }
            var json = CommandParser.DetectFlagInType(registration.SettingsType, args, "Json");
            if (!CommandParser.TryParseLeaf(registration.SettingsType, args, out var settings, out var parseError)) {
                return CommandErrorWriter.Write(configuration.Logger, json, parseError,
                    compact: CommandParser.DetectEventStream(registration.SettingsType, args));
            }
            return await RunCommandAsync(registration, settings);
        }

        /// <summary>
        /// Validates and runs one parsed executable command.
        /// </summary>
        private async Task<int> RunCommandAsync(CommandRegistration registration, CommandSettings settings)
        {
            var error = settings.Validate(configuration.Logger);
            if (error is not null) {
                return CommandErrorWriter.Write(configuration.Logger, CommandParser.WantsJsonError(settings), error,
                    includeDiagnostics: configuration.Logger?.IsEnabled(LogLevel.Debug) == true,
                    compact: CommandParser.WantsEventStream(settings));
            }
            var command = CreateCommand(registration.CommandType);
            if (command is null) {
                return 1;
            }
            var executeMethod = registration.CommandType.GetMethod("ExecuteAsync",
                BindingFlags.Public | BindingFlags.Instance);
            var task = (Task<int>)executeMethod.Invoke(command, [settings, CancellationToken.None]);
            return await task;
        }

        /// <summary>
        /// Creates an instance of the command type.
        /// </summary>
        private object CreateCommand(Type commandType)
        {
            var ctorWithLogger = commandType.GetConstructor([typeof(ILogger)]);
            if (ctorWithLogger is not null) {
                return ctorWithLogger.Invoke([configuration.Logger]);
            }
            var ctorDefault = commandType.GetConstructor(Type.EmptyTypes);
            if (ctorDefault is not null) {
                return ctorDefault.Invoke(null);
            }
            Console.Error.WriteLine($"Error: No suitable constructor found for command {commandType.Name}.");
            return null;
        }

        /// <summary>
        /// Returns a copy of the argument array with the element at the given index removed.
        /// </summary>
        private static string[] RemoveAt(string[] args, int index) =>
            index < 0 ? args : [.. args[..index], .. args[(index + 1)..]];

        /// <summary>
        /// Capitalizes the first letter of a command name for readable messages.
        /// </summary>
        private static string Capitalize(string value) =>
            string.IsNullOrEmpty(value) ? value : char.ToUpperInvariant(value[0]) + value[1..];
    }

    /// <summary>
    /// Reflection-based, metadata-aware command-line argument parser. Reads
    /// <see cref="CommandOptionAttribute"/> and <see cref="CommandArgumentAttribute"/> from settings
    /// properties to map CLI tokens to values. Accepts only explicitly declared option aliases.
    /// </summary>
    internal static class CommandParser
    {
        /// <summary>
        /// The kinds of outcome produced by resolving a nested command group.
        /// </summary>
        internal enum GroupResolutionKind
        {
            /// <summary>
            /// The group help should be printed.
            /// </summary>
            GroupHelp,

            /// <summary>
            /// The resolved leaf help should be printed.
            /// </summary>
            LeafHelp,

            /// <summary>
            /// No leaf command was supplied.
            /// </summary>
            MissingCommand,

            /// <summary>
            /// An unrecognized leaf command was supplied.
            /// </summary>
            UnknownCommand,

            /// <summary>
            /// A parser error occurred before a leaf could resolve.
            /// </summary>
            Error,

            /// <summary>
            /// A leaf command resolved and should be parsed and executed.
            /// </summary>
            Leaf
        }

        /// <summary>
        /// The result of resolving a nested command group.
        /// </summary>
        internal sealed record GroupResolution(
            GroupResolutionKind Kind,
            CommandRegistration Leaf = null,
            string[] LeafArgs = null,
            string UnknownName = null,
            CommandError Error = null);

        /// <summary>
        /// Describes one option recognized by a command settings type.
        /// </summary>
        internal sealed record OptionDefinition(
            string PropertyName,
            Type PropertyType,
            string[] Names,
            string ValueName)
        {
            /// <summary>
            /// Whether the option is a presence-only boolean flag.
            /// </summary>
            public bool IsFlag => PropertyType == typeof(bool);
        }

        /// <summary>
        /// Builds an alias-to-definition map for a single settings type (declared and inherited).
        /// </summary>
        internal static IReadOnlyDictionary<string, OptionDefinition> GetOptionMap(Type settingsType)
        {
            var map = new Dictionary<string, OptionDefinition>(StringComparer.Ordinal);
            if (settingsType is null) {
                return map;
            }
            foreach (var property in settingsType.GetProperties(BindingFlags.Public | BindingFlags.Instance)) {
                var attribute = property.GetCustomAttribute<CommandOptionAttribute>();
                if (attribute is null) {
                    continue;
                }
                var definition = new OptionDefinition(
                    property.Name, property.PropertyType, attribute.Names, attribute.ValueName);
                foreach (var alias in attribute.Names) {
                    map[alias] = definition;
                }
            }
            return map;
        }

        /// <summary>
        /// Builds the option map shared identically by every supplied leaf settings type.
        /// </summary>
        internal static IReadOnlyDictionary<string, OptionDefinition> GetSharedOptionMap(
            IEnumerable<Type> settingsTypes)
        {
            var leafMaps = settingsTypes
                .Where(type => type is not null)
                .Select(GetOptionMap)
                .ToList();
            var shared = new Dictionary<string, OptionDefinition>(StringComparer.Ordinal);
            if (leafMaps.Count == 0) {
                return shared;
            }
            foreach (var (alias, definition) in leafMaps[0]) {
                if (leafMaps.All(map => map.TryGetValue(alias, out var other)
                    && other.PropertyName == definition.PropertyName
                    && other.PropertyType == definition.PropertyType)) {
                    shared[alias] = definition;
                }
            }
            return shared;
        }

        /// <summary>
        /// Validates that no option alias is declared ambiguously across a group's leaves.
        /// </summary>
        internal static void ValidateGroupOptions(IEnumerable<Type> settingsTypes)
        {
            var union = new Dictionary<string, OptionDefinition>(StringComparer.Ordinal);
            foreach (var settingsType in settingsTypes.Where(type => type is not null)) {
                foreach (var (alias, definition) in GetOptionMap(settingsType)) {
                    if (union.TryGetValue(alias, out var existing)
                        && (existing.PropertyType != definition.PropertyType
                            || existing.PropertyName != definition.PropertyName)) {
                        throw new InvalidOperationException(
                            $"Option '{alias}' is declared ambiguously within one command group.");
                    }
                    union[alias] = definition;
                }
            }
        }

        /// <summary>
        /// Returns the index of the first positional token, honoring the <c>--</c> marker; -1 if none.
        /// </summary>
        internal static int FindFirstPositional(string[] args)
        {
            for (int i = 0; i < args.Length; i++) {
                if (args[i] == "--") {
                    return i + 1 < args.Length ? i + 1 : -1;
                }
                if (!args[i].StartsWith('-')) {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// Returns the argument slice before the <c>--</c> marker, where options are still legal.
        /// </summary>
        internal static string[] OptionScope(string[] args)
        {
            int marker = Array.IndexOf(args, "--");
            return marker < 0 ? args : args[..marker];
        }

        /// <summary>
        /// Returns whether the arguments contain a bare help token before any <c>--</c> marker.
        /// </summary>
        internal static bool ContainsHelpToken(string[] args) =>
            OptionScope(args).Any(token => token is "-h" or "--help");

        /// <summary>
        /// Returns whether the arguments contain the exact token before any <c>--</c> marker.
        /// </summary>
        internal static bool ContainsToken(string[] args, string token) =>
            OptionScope(args).Any(candidate => candidate == token);

        /// <summary>
        /// Detects a presence-only flag by property name within a shared option map.
        /// </summary>
        internal static bool DetectFlag(
            string[] args,
            IReadOnlyDictionary<string, OptionDefinition> options,
            string propertyName)
        {
            foreach (var token in OptionScope(args)) {
                if (options.TryGetValue(token, out var definition)
                    && definition.IsFlag
                    && definition.PropertyName == propertyName) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Detects a presence-only flag by property name within one settings type.
        /// </summary>
        internal static bool DetectFlagInType(Type settingsType, string[] args, string propertyName) =>
            DetectFlag(args, GetOptionMap(settingsType), propertyName);

        /// <summary>
        /// Detects the opt-in live event stream from unparsed leaf args when a leaf parse fails.
        /// </summary>
        /// <remarks>
        /// A leaf selects the compact one-line error envelope only when it declares both
        /// <c>--events</c> and <c>--json</c> and both are supplied as presence-only flags, matching
        /// the parsed-settings contract in <see cref="WantsEventStream"/>.
        /// </remarks>
        internal static bool DetectEventStream(Type settingsType, string[] args) =>
            DetectFlagInType(settingsType, args, "Events")
            && DetectFlagInType(settingsType, args, "Json");

        /// <summary>
        /// Returns whether parsed settings requested structured JSON errors via a declared
        /// <c>--json</c> boolean option.
        /// </summary>
        internal static bool WantsJsonError(CommandSettings settings) =>
            settings?.GetType().GetProperty("Json", BindingFlags.Public | BindingFlags.Instance)
                is { PropertyType: var type } property
            && type == typeof(bool)
            && (bool)property.GetValue(settings);

        /// <summary>
        /// Returns whether parsed settings requested the opt-in live event stream via declared
        /// <c>--events</c> and <c>--json</c> boolean options.
        /// </summary>
        /// <remarks>
        /// Transform execution and existing-change review declare an <c>Events</c> boolean.
        /// A true result also selects their compact one-line error envelope.
        /// </remarks>
        internal static bool WantsEventStream(CommandSettings settings) =>
            settings?.GetType().GetProperty("Events", BindingFlags.Public | BindingFlags.Instance)
                is { PropertyType: var type } property
            && type == typeof(bool)
            && (bool)property.GetValue(settings)
            && WantsJsonError(settings);

        /// <summary>
        /// The built-in global debug flag aliases recognized before or after native commands.
        /// </summary>
        private static readonly string[] DebugAliases = ["-d", "-debug", "--debug"];

        /// <summary>
        /// Returns whether an option name is the built-in global debug flag.
        /// </summary>
        internal static bool IsDebugAlias(string name) => Array.IndexOf(DebugAliases, name) >= 0;

        /// <summary>
        /// Detects the built-in global debug flag by scanning option-scope tokens.
        /// </summary>
        /// <remarks>
        /// The flag is recognized as a bare token before the <c>--</c> marker and is never the
        /// value of another option, so debug verbosity is decided by metadata rather than a raw
        /// substring search over the whole command line.
        /// </remarks>
        internal static bool DetectGlobalDebug(string[] args) =>
            OptionScope(args).Any(IsDebugAlias);

        /// <summary>
        /// The built-in root option flags accepted when no positional command is present.
        /// </summary>
        private static readonly string[] RootOptionFlags = ["-h", "--help", "--version", "-d", "--debug"];

        /// <summary>
        /// Validates root option syntax before help is shown when no positional command is present.
        /// </summary>
        /// <remarks>
        /// Only the built-in root flags are accepted, and none take a value, so unknown or
        /// value-bearing root options report a typed usage error instead of falling through to help.
        /// </remarks>
        internal static CommandError ValidateRootOptions(string[] args)
        {
            foreach (var token in OptionScope(args)) {
                var (name, _, hasValue) = SplitOption(token);
                if (Array.IndexOf(RootOptionFlags, name) < 0) {
                    return new CommandError("unknown_option", $"Unknown option '{token}'.",
                        "Run `compose --help` to see available commands.");
                }
                if (hasValue) {
                    return new CommandError("unexpected_option_value", $"Option '{name}' does not take a value.");
                }
            }
            return null;
        }

        /// <summary>
        /// Resolves a nested command group to help, a leaf, or a typed error.
        /// </summary>
        internal static GroupResolution ResolveGroup(
            string[] args,
            IReadOnlyDictionary<string, OptionDefinition> sharedOptions,
            List<CommandRegistration> leaves)
        {
            int leafIndex = -1;
            for (int i = 0; i < args.Length; i++) {
                var token = args[i];
                if (token == "--") {
                    if (i + 1 < args.Length) {
                        leafIndex = i + 1;
                    }
                    break;
                }
                if (token is "-h" or "--help") {
                    return new GroupResolution(GroupResolutionKind.GroupHelp);
                }
                if (!token.StartsWith('-') || token == "-") {
                    leafIndex = i;
                    break;
                }
                var (name, _, hasValue) = SplitOption(token);
                if (name is "-h" or "--help") {
                    return new GroupResolution(GroupResolutionKind.Error, Error: new CommandError(
                        "unexpected_option_value", $"Option '{name}' does not take a value."));
                }
                if (IsDebugAlias(name)) {
                    if (hasValue) {
                        return new GroupResolution(GroupResolutionKind.Error, Error: new CommandError(
                            "unexpected_option_value", $"Option '{name}' does not take a value."));
                    }
                    continue;
                }
                if (!sharedOptions.TryGetValue(name, out var definition)) {
                    return new GroupResolution(GroupResolutionKind.Error, Error: new CommandError(
                        "unknown_option", $"Unknown option '{token}'."));
                }
                if (definition.IsFlag) {
                    if (hasValue) {
                        return new GroupResolution(GroupResolutionKind.Error, Error: new CommandError(
                            "unexpected_option_value", $"Option '{name}' does not take a value."));
                    }
                    continue;
                }
                if (hasValue) {
                    continue;
                }
                var next = i + 1 < args.Length ? args[i + 1] : null;
                if (next is "-h" or "--help") {
                    return new GroupResolution(GroupResolutionKind.GroupHelp);
                }
                if (!NextIsValue(next, definition.PropertyType)) {
                    return new GroupResolution(GroupResolutionKind.Error, Error: new CommandError(
                        "missing_option_value", $"Option '{name}' requires a value."));
                }
                i++;
            }
            if (leafIndex < 0) {
                return new GroupResolution(GroupResolutionKind.MissingCommand);
            }
            var leafName = args[leafIndex];
            var leaf = leaves.Find(candidate =>
                candidate.Name.Equals(leafName, StringComparison.OrdinalIgnoreCase));
            if (leaf is null) {
                return new GroupResolution(GroupResolutionKind.UnknownCommand, UnknownName: leafName);
            }
            var leafArgs = (string[])[.. args[..leafIndex], .. args[(leafIndex + 1)..]];
            if (ContainsHelpToken(leafArgs)) {
                return new GroupResolution(GroupResolutionKind.LeafHelp, Leaf: leaf);
            }
            return new GroupResolution(GroupResolutionKind.Leaf, Leaf: leaf, LeafArgs: leafArgs);
        }

        /// <summary>
        /// Parses command-line arguments into a new settings instance using strict leaf isolation.
        /// </summary>
        internal static bool TryParseLeaf(
            Type settingsType,
            string[] args,
            out CommandSettings settings,
            out CommandError error)
        {
            error = null;
            settings = settingsType is null
                ? null
                : (CommandSettings)Activator.CreateInstance(settingsType);
            var properties = settingsType?.GetProperties(BindingFlags.Public | BindingFlags.Instance) ?? [];
            var optionMap = new Dictionary<string, (PropertyInfo Prop, OptionDefinition Definition)>(
                StringComparer.Ordinal);
            var arguments = new List<(PropertyInfo Prop, CommandArgumentAttribute Attr)>();
            foreach (var prop in properties) {
                var optAttr = prop.GetCustomAttribute<CommandOptionAttribute>();
                if (optAttr is not null) {
                    var definition = new OptionDefinition(
                        prop.Name, prop.PropertyType, optAttr.Names, optAttr.ValueName);
                    foreach (var alias in optAttr.Names) {
                        optionMap[alias] = (prop, definition);
                    }
                }
                var argAttr = prop.GetCustomAttribute<CommandArgumentAttribute>();
                if (argAttr is not null) {
                    arguments.Add((prop, argAttr));
                }
            }
            arguments.Sort((left, right) => left.Attr.Position.CompareTo(right.Attr.Position));
            ApplyDefaults(settings, properties);
            var arrayAccumulators = new Dictionary<PropertyInfo, List<object>>();
            int positionalIndex = 0;
            bool endOfOptions = false;
            for (int i = 0; i < args.Length; i++) {
                var token = args[i];
                if (!endOfOptions && token == "--") {
                    endOfOptions = true;
                    continue;
                }
                bool isOption = !endOfOptions && token.StartsWith('-') && token != "-";
                if (isOption) {
                    var (name, inlineValue, hasValue) = SplitOption(token);
                    if (!optionMap.TryGetValue(name, out var entry)) {
                        if (IsDebugAlias(name)) {
                            // The built-in global debug flag is recognized on every leaf even when
                            // the leaf settings do not declare it; its verbosity effect is applied
                            // separately from the resolved logger.
                            if (hasValue) {
                                error = new CommandError(
                                    "unexpected_option_value", $"Option '{name}' does not take a value.");
                                return false;
                            }
                            continue;
                        }
                        error = new CommandError("unknown_option", $"Unknown option '{token}'.");
                        return false;
                    }
                    var (prop, definition) = entry;
                    if (definition.IsFlag) {
                        if (hasValue) {
                            error = new CommandError(
                                "unexpected_option_value", $"Option '{name}' does not take a value.");
                            return false;
                        }
                        prop?.SetValue(settings, true);
                        continue;
                    }
                    string rawValue;
                    if (hasValue) {
                        rawValue = inlineValue;
                    }
                    else if (i + 1 < args.Length && NextIsValue(args[i + 1], definition.PropertyType)) {
                        rawValue = args[++i];
                    }
                    else {
                        error = new CommandError("missing_option_value", $"Option '{name}' requires a value.");
                        return false;
                    }
                    if (definition.PropertyType.IsArray) {
                        var elementType = definition.PropertyType.GetElementType();
                        if (!TryConvert(rawValue, elementType, out var element)) {
                            error = new CommandError(
                                "invalid_option_value", $"Invalid value '{rawValue}' for option '{name}'.");
                            return false;
                        }
                        if (prop is not null) {
                            if (!arrayAccumulators.TryGetValue(prop, out var list)) {
                                list = [];
                                arrayAccumulators[prop] = list;
                            }
                            list.Add(element);
                        }
                        continue;
                    }
                    if (!TryConvert(rawValue, definition.PropertyType, out var value)) {
                        error = new CommandError(
                            "invalid_option_value", $"Invalid value '{rawValue}' for option '{name}'.");
                        return false;
                    }
                    prop?.SetValue(settings, value);
                    continue;
                }
                if (positionalIndex >= arguments.Count) {
                    error = new CommandError("unexpected_argument", $"Unexpected argument '{token}'.");
                    return false;
                }
                var (argProp, _) = arguments[positionalIndex];
                if (!TryConvert(token, argProp.PropertyType, out var argValue)) {
                    error = new CommandError(
                        "invalid_argument", $"Invalid value '{token}' for argument.");
                    return false;
                }
                argProp.SetValue(settings, argValue);
                positionalIndex++;
            }
            foreach (var (prop, list) in arrayAccumulators) {
                var elementType = prop.PropertyType.GetElementType();
                var array = Array.CreateInstance(elementType, list.Count);
                for (int j = 0; j < list.Count; j++) {
                    array.SetValue(list[j], j);
                }
                prop.SetValue(settings, array);
            }
            return true;
        }

        /// <summary>
        /// Applies <see cref="DefaultValueAttribute"/> values with invariant conversion.
        /// </summary>
        private static void ApplyDefaults(CommandSettings settings, PropertyInfo[] properties)
        {
            foreach (var prop in properties) {
                var defaultAttr = prop.GetCustomAttribute<DefaultValueAttribute>();
                if (defaultAttr?.Value is null) {
                    continue;
                }
                var targetType = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
                if (targetType.IsEnum) {
                    prop.SetValue(settings, Enum.ToObject(targetType, defaultAttr.Value));
                }
                else {
                    prop.SetValue(settings, Convert.ChangeType(defaultAttr.Value, targetType, CultureInfo.InvariantCulture));
                }
            }
        }

        /// <summary>
        /// Splits a token into its option name and optional inline <c>=</c> value.
        /// </summary>
        private static (string Name, string Value, bool HasValue) SplitOption(string token)
        {
            int equalsIndex = token.IndexOf('=');
            return equalsIndex > 0
                ? (token[..equalsIndex], token[(equalsIndex + 1)..], true)
                : (token, null, false);
        }

        /// <summary>
        /// Returns whether the next token can be consumed as a value for a value-taking option.
        /// Dash-prefixed values require equals syntax unless they are negative numbers for a numeric option.
        /// </summary>
        private static bool NextIsValue(string next, Type propertyType)
        {
            if (next is null) {
                return false;
            }
            if (!next.StartsWith('-') || next == "-") {
                return true;
            }
            var targetType = propertyType.IsArray
                ? propertyType.GetElementType()
                : Nullable.GetUnderlyingType(propertyType) ?? propertyType;
            if (targetType == typeof(int) || targetType == typeof(long) || targetType == typeof(double)) {
                return double.TryParse(next, NumberStyles.Float | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out _);
            }
            return false;
        }

        /// <summary>
        /// Converts a string value to the target type, unwrapping nullables and using invariant culture.
        /// </summary>
        private static bool TryConvert(string value, Type targetType, out object result)
        {
            result = null;
            var underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;
            try {
                if (underlying == typeof(string)) {
                    result = value;
                }
                else if (underlying == typeof(bool)) {
                    result = bool.Parse(value);
                }
                else if (underlying == typeof(int)) {
                    result = int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
                }
                else if (underlying == typeof(long)) {
                    result = long.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
                }
                else if (underlying == typeof(double)) {
                    result = double.Parse(value, NumberStyles.Float | NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture);
                }
                else if (underlying == typeof(FileInfo)) {
                    result = new FileInfo(value);
                }
                else if (underlying == typeof(DirectoryInfo)) {
                    result = new DirectoryInfo(value);
                }
                else if (underlying.IsEnum) {
                    return TryParseEnum(underlying, value, out result);
                }
                else {
                    result = Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
                }
                return true;
            }
            catch {
                result = null;
                return false;
            }
        }

        /// <summary>
        /// Parses one enum option value by name, rejecting numeric inputs and undefined members.
        /// </summary>
        /// <remarks>
        /// Enum options accept declared names only. Numeric inputs, undefined non-flags values, and
        /// flag masks with bits outside the declared set are rejected so option parsing never
        /// silently binds an out-of-range enum.
        /// </remarks>
        private static bool TryParseEnum(Type enumType, string value, out object result)
        {
            result = null;
            var text = value?.Trim();
            if (string.IsNullOrEmpty(text) || HasNumericComponent(text)) {
                return false;
            }
            if (!Enum.TryParse(enumType, text, ignoreCase: true, out var parsed)) {
                return false;
            }
            if (enumType.IsDefined(typeof(FlagsAttribute), inherit: false)) {
                if (!IsDefinedFlagMask(enumType, parsed)) {
                    return false;
                }
            }
            else if (!Enum.IsDefined(enumType, parsed)) {
                return false;
            }
            result = parsed;
            return true;
        }

        /// <summary>
        /// Returns whether any comma-separated component of an enum value is a numeric literal.
        /// </summary>
        private static bool HasNumericComponent(string text) =>
            text.Split(',').Any(part => long.TryParse(
                part.Trim(), NumberStyles.Integer | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out _));

        /// <summary>
        /// Returns whether a parsed flags value only sets bits declared by the enum type.
        /// </summary>
        private static bool IsDefinedFlagMask(Type enumType, object parsed)
        {
            long mask = 0;
            foreach (var declared in Enum.GetValues(enumType)) {
                mask |= Convert.ToInt64(declared, CultureInfo.InvariantCulture);
            }
            long value = Convert.ToInt64(parsed, CultureInfo.InvariantCulture);
            return value == 0 ? Enum.IsDefined(enumType, parsed) : (value & ~mask) == 0;
        }
    }

    /// <summary>
    /// Renders CLI help text using ANSI terminal codes.
    /// </summary>
    internal static class HelpRenderer
    {
        private const string BannerArt =
            " ██████╗ ██████╗ ███╗   ███╗██████╗  ██████╗ ███████╗███████╗\n" +
            "██╔════╝██╔═══██╗████╗ ████║██╔══██╗██╔═══██╗██╔════╝██╔════╝\n" +
            "██║     ██║   ██║██╔████╔██║██████╔╝██║   ██║███████╗█████╗  \n" +
            "██║     ██║   ██║██║╚██╔╝██║██╔═══╝ ██║   ██║╚════██║██╔══╝  \n" +
            "╚██████╗╚██████╔╝██║ ╚═╝ ██║██║     ╚██████╔╝███████║███████╗\n" +
            " ╚═════╝ ╚═════╝ ╚═╝     ╚═╝╚═╝      ╚═════╝ ╚══════╝╚══════╝";

        /// <summary>
        /// Prints top-level application help (banner + commands + usage).
        /// </summary>
        internal static void PrintAppHelp(CommandAppConfiguration configuration)
        {
            Console.WriteLine();
            Console.WriteLine(BannerArt);
            var simpleVersion = VersionUtils.GetSimpleComposeVersion();
            Console.WriteLine($"Compose - Transform and review your code with AI at scale{Style($" · v{simpleVersion}", Dim)}");
            Console.WriteLine();
            Console.WriteLine(Style("USAGE:", Yellow));
            Console.WriteLine($"    {configuration.ApplicationName} [command] [options]");
            Console.WriteLine();
            Console.WriteLine(Style("COMMANDS:", Yellow));
            int maxNameLen = 0;
            foreach (var cmd in configuration.Commands.Where(command => !command.IsHidden)) {
                maxNameLen = Math.Max(maxNameLen, cmd.Name.Length);
            }
            int col = maxNameLen + 4;
            foreach (var cmd in configuration.Commands.Where(command => !command.IsHidden)) {
                Console.WriteLine($"    {Style(cmd.Name.PadRight(col), Cyan)}{cmd.Description}");
            }
            Console.WriteLine();
            Console.WriteLine(Style("OPTIONS:", Yellow));
            Console.WriteLine($"    {Style("-h, --help".PadRight(col), Grey)}Show help information");
            Console.WriteLine($"    {Style("--version".PadRight(col), Grey)}Show version information");
            Console.WriteLine();
        }

        /// <summary>
        /// Prints version information.
        /// </summary>
        internal static void PrintVersion(CommandAppConfiguration configuration)
        {
            var fullVersion = configuration.ApplicationVersion ?? "";
            var versionLines = fullVersion.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in versionLines) {
                Console.WriteLine(line.TrimEnd());
            }
        }

        /// <summary>
        /// Prints generated help for one command or leaf, generated from its settings type.
        /// </summary>
        internal static void PrintCommandHelp(CommandAppConfiguration configuration, CommandRegistration registration, string commandPath = null)
        {
            var displayPath = commandPath ?? registration.Name;
            Console.WriteLine();
            Console.WriteLine(Style("DESCRIPTION:", Yellow));
            Console.WriteLine($"    {registration.Description}");
            Console.WriteLine();
            Console.WriteLine(Style("USAGE:", Yellow));
            var arguments = GetArgumentsFromSettings(registration.SettingsType);
            var argumentUsage = arguments.Count == 0
                ? ""
                : $" {string.Join(" ", arguments.Select(argument => argument.Template))}";
            Console.WriteLine($"    {configuration.ApplicationName} {displayPath}{argumentUsage} [options]");
            Console.WriteLine();
            if (arguments.Count > 0) {
                Console.WriteLine(Style("ARGUMENTS:", Yellow));
                int maxArgLen = arguments.Max(argument => argument.Template.Length);
                int argCol = maxArgLen + 4;
                foreach (var (template, description) in arguments) {
                    Console.WriteLine($"    {Style(template.PadRight(argCol), Grey)}{description}");
                }
                Console.WriteLine();
            }
            Console.WriteLine(Style("OPTIONS:", Yellow));
            var options = GetOptionsFromSettings(registration.SettingsType);
            int maxOptLen = 0;
            foreach (var (template, _, _) in options) {
                maxOptLen = Math.Max(maxOptLen, template.Length);
            }
            maxOptLen = Math.Max(maxOptLen, "-h, --help".Length);
            int col = maxOptLen + 4;
            foreach (var (template, description, defaultVal) in options) {
                var line = $"    {Style(template.PadRight(col), Grey)}{description}";
                if (defaultVal is not null) {
                    line += Style($" [default: {defaultVal}]", Dim);
                }
                Console.WriteLine(line);
            }
            Console.WriteLine($"    {Style("-h, --help".PadRight(col), Grey)}Show help information");
            Console.WriteLine();
        }

        /// <summary>
        /// Prints generated help for one nested command group, with optional domain guidance.
        /// </summary>
        internal static void PrintGroupHelp(CommandAppConfiguration configuration, CommandGroupRegistration registration)
        {
            Console.WriteLine();
            Console.WriteLine(Style("DESCRIPTION:", Yellow));
            Console.WriteLine($"    {registration.Description}");
            Console.WriteLine();
            Console.WriteLine(Style("USAGE:", Yellow));
            Console.WriteLine($"    {configuration.ApplicationName} {registration.Name} <COMMAND> [options]");
            Console.WriteLine();
            Console.WriteLine(Style("COMMANDS:", Yellow));
            var commands = registration.Commands.Where(command => !command.IsHidden).ToList();
            var sharedOptions = GetSharedOptionsForHelp(commands.Select(command => command.SettingsType));
            int col = commands.Select(command => command.Name.Length)
                .Concat(sharedOptions.Select(option => option.Template.Length))
                .Append("-d, --debug".Length)
                .Max() + 4;
            foreach (var command in commands) {
                Console.WriteLine($"    {Style(command.Name.PadRight(col), Cyan)}{command.Description}");
            }
            Console.WriteLine();
            Console.WriteLine(Style("OPTIONS:", Yellow));
            foreach (var (template, description, defaultVal) in sharedOptions) {
                var line = $"    {Style(template.PadRight(col), Grey)}{description}";
                if (defaultVal is not null) {
                    line += Style($" [default: {defaultVal}]", Dim);
                }
                Console.WriteLine(line);
            }
            Console.WriteLine($"    {Style("-d, --debug".PadRight(col), Grey)}Set the verbosity level to debug");
            Console.WriteLine($"    {Style("-h, --help".PadRight(col), Grey)}Show help information");
            registration.GroupHelpGuidance?.Invoke();
            Console.WriteLine();
        }

        /// <summary>
        /// Collects the option intersection shared identically by every visible leaf in a group.
        /// </summary>
        /// <remarks>
        /// Only options declared by every leaf with matching aliases and type are legal before the
        /// leaf token, so group help advertises exactly that intersection plus the global flags.
        /// </remarks>
        private static List<(string Template, string Description, string DefaultValue)> GetSharedOptionsForHelp(
            IEnumerable<Type> leafSettingsTypes)
        {
            var types = leafSettingsTypes.Where(type => type is not null).ToList();
            if (types.Count == 0) {
                return [];
            }
            var sharedProperties = CommandParser.GetSharedOptionMap(types).Values
                .Select(definition => definition.PropertyName)
                .ToHashSet(StringComparer.Ordinal);
            var result = new List<(string, string, string)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in types[0].GetProperties(BindingFlags.Public | BindingFlags.Instance)) {
                var optAttr = prop.GetCustomAttribute<CommandOptionAttribute>();
                if (optAttr is null || IsHelpOption(optAttr)) {
                    continue;
                }
                if (!sharedProperties.Contains(prop.Name) || !seen.Add(prop.Name)) {
                    continue;
                }
                var descAttr = prop.GetCustomAttribute<DescriptionAttribute>();
                var defaultAttr = prop.GetCustomAttribute<DefaultValueAttribute>();
                string defaultVal = null;
                if (defaultAttr?.Value is not null && defaultAttr.Value is not false) {
                    defaultVal = defaultAttr.Value.ToString();
                }
                result.Add((NormalizeTemplate(optAttr.Template), descAttr?.Description ?? "", defaultVal));
            }
            return result;
        }

        /// <summary>
        /// Collects positional argument metadata from a settings type.
        /// </summary>
        private static List<(string Template, string Description)> GetArgumentsFromSettings(Type settingsType)
        {
            var result = new List<(int Position, string Template, string Description)>();
            var properties = settingsType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (var prop in properties) {
                var argAttr = prop.GetCustomAttribute<CommandArgumentAttribute>();
                if (argAttr is null) {
                    continue;
                }
                var descAttr = prop.GetCustomAttribute<DescriptionAttribute>();
                result.Add((argAttr.Position, argAttr.Template, descAttr?.Description ?? ""));
            }
            return [.. result
                .OrderBy(argument => argument.Position)
                .Select(argument => (argument.Template, argument.Description))];
        }

        /// <summary>
        /// Collects option metadata from a settings type and all its base classes.
        /// </summary>
        private static List<(string Template, string Description, string DefaultValue)> GetOptionsFromSettings(Type settingsType)
        {
            var result = new List<(string, string, string)>();
            var properties = settingsType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (var prop in properties) {
                var optAttr = prop.GetCustomAttribute<CommandOptionAttribute>();
                if (optAttr is null || IsHelpOption(optAttr)) {
                    continue;
                }
                var template = NormalizeTemplate(optAttr.Template);
                var descAttr = prop.GetCustomAttribute<DescriptionAttribute>();
                var description = descAttr?.Description ?? "";
                var defaultAttr = prop.GetCustomAttribute<DefaultValueAttribute>();
                string defaultVal = null;
                if (defaultAttr?.Value is not null && defaultAttr.Value is not false) {
                    defaultVal = defaultAttr.Value.ToString();
                }
                result.Add((template, description, defaultVal));
            }
            return result;
        }

        /// <summary>
        /// Returns whether an option is the built-in help flag rendered by the help renderer.
        /// </summary>
        private static bool IsHelpOption(CommandOptionAttribute option) =>
            option.Names.Any(name => name is "-h" or "--help");

        /// <summary>
        /// Normalizes an option template for help output.
        /// Converts "-i|--install &lt;DIR&gt;" to "-i, --install &lt;DIR&gt;".
        /// </summary>
        private static string NormalizeTemplate(string template)
        {
            var parts = template.Split(' ', 2);
            var namePart = parts[0];
            var valuePart = parts.Length > 1 ? $" {parts[1]}" : "";
            var names = namePart.Split('|').Select(name => name.Trim());
            return string.Join(", ", names) + valuePart;
        }
    }

}
