// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ApplicationInsights;
using Microsoft.Extensions.Logging;
using MSStore.API.Packaged.Models;
using MSStore.CLI.Helpers;
using MSStore.CLI.ProjectConfigurators;
using MSStore.CLI.Services;
using Spectre.Console;

namespace MSStore.CLI.Commands
{
    internal class PublishCommand : Command
    {
        internal const long DefaultUploadTimeoutSeconds = 100;

        internal const long MinUploadTimeoutSeconds = 100;
        internal const long MaxUploadTimeoutSeconds = 100000;

        internal static readonly Option<string> FlightIdOption;
        internal static readonly Option<float?> PackageRolloutPercentageOption;
        internal static readonly Option<bool?> MandatoryUpdateOption;
        internal static readonly Option<DateTime?> MandatoryUpdateEffectiveDateOption;
        internal static readonly Option<string?> PriceIdOption;
        internal static readonly Option<long> UploadTimeoutOption;
        private static readonly Option<DirectoryInfo?> InputDirectoryOption;
        private static readonly Option<string> AppIdOption;
        private static readonly Option<bool> NoCommitOption;

        static PublishCommand()
        {
            FlightIdOption = new Option<string>("--flightId", "-f")
            {
                Description = "Specifies the Flight Id where the package will be published."
            };
            PackageRolloutPercentageOption = new Option<float?>("--packageRolloutPercentage", "-prp")
            {
                Description = "Specifies the rollout percentage of the package. The value must be between 0 and 100.",
                CustomParser = result =>
                {
                    if (result.Tokens.Count == 0)
                    {
                        return 100f;
                    }

                    string? percentage = result.Tokens.Single().Value;
                    if (!float.TryParse(percentage, out float parsedPercentage))
                    {
                        result.AddError("Invalid rollout percentage. The value must be between 0 and 100.");
                        return 100f;
                    }
                    else if (parsedPercentage < 0 || parsedPercentage > 100)
                    {
                        result.AddError("Invalid rollout percentage. The value must be between 0 and 100.");
                        return 100f;
                    }
                    else
                    {
                        return parsedPercentage;
                    }
                }
            };

            MandatoryUpdateOption = new Option<bool?>("--mandatoryUpdate", "-mu")
            {
                Description = "Marks the package update as mandatory ('true') or not mandatory ('false'). Passing the option without a value means 'true'. If omitted, the submission keeps the setting it was created with, which Partner Center copies from the last published submission.",
                Arity = ArgumentArity.ZeroOrOne,
                CustomParser = result =>
                {
                    if (result.Tokens.Count == 0)
                    {
                        return true;
                    }

                    if (!bool.TryParse(result.Tokens.Single().Value, out bool parsedMandatoryUpdate))
                    {
                        result.AddError("Invalid mandatory update value. The value must be 'true' or 'false'.");
                        return null;
                    }

                    return parsedMandatoryUpdate;
                }
            };

            MandatoryUpdateEffectiveDateOption = new Option<DateTime?>("--mandatoryUpdateEffectiveDate", "-mued")
            {
                Description = "Specifies the date and time from which the update is mandatory, in ISO 8601 format. Treated as UTC when no offset is given. Requires '--mandatoryUpdate'. If omitted, the update is mandatory from the moment it is published.",
                CustomParser = result =>
                {
                    if (!DateTime.TryParse(result.Tokens.Single().Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime parsedDate))
                    {
                        result.AddError("Invalid mandatory update effective date. The value must be a date and time in ISO 8601 format, for example '2026-12-01T09:00:00Z'.");
                        return null;
                    }

                    return parsedDate;
                }
            };

            PriceIdOption = new Option<string?>("--priceId", "-pid")
            {
                Description = "Specifies the base price tier to set on the submission, for example 'Tier1012', 'Free' or 'NotAvailable'. Only needed when the Store reports a base price the submission API will not accept back, which happens when the price is managed per market from Partner Center. This sets a single base price for the product rather than preserving per-market prices, so consider '--noCommit' to review the submission before it goes live.",
                CustomParser = result =>
                {
                    if (result.Tokens.Count == 0)
                    {
                        return null;
                    }

                    if (!PriceIds.TryNormalize(result.Tokens.Single().Value, out var normalized))
                    {
                        result.AddError("Invalid price id. The value must be 'Free', 'NotAvailable', or a tier such as 'Tier1012'.");
                        return null;
                    }

                    return normalized;
                }
            };

            InputDirectoryOption = new Option<DirectoryInfo?>("--inputDirectory", "-i")
            {
                Description = "The directory where the '.msix' or '.msixupload' file to be used for the publishing command. If not provided, the cli will try to find the best candidate based on the 'pathOrUrl' argument.",
                CustomParser = result =>
                {
                    if (result.Tokens.Count == 0)
                    {
                        return null;
                    }

                    string? directoryPath = result.Tokens.Single().Value;
                    if (!Directory.Exists(directoryPath))
                    {
                        result.AddError("Input directory does not exist.");
                        return null;
                    }
                    else
                    {
                        return new DirectoryInfo(directoryPath);
                    }
                }
            };

            AppIdOption = new Option<string>("--appId", "-id")
            {
                Description = "Specifies the Application Id. Only needed if the project has not been initialized before with the 'init' command."
            };

            NoCommitOption = new Option<bool>("--noCommit", "-nc")
            {
                Description = "Disables committing the submission, keeping it in draft state.",
                DefaultValueFactory = _ => false
            };

            UploadTimeoutOption = new Option<long>("--uploadTimeout", "-ut")
            {
                Description = "Specifies timeout in seconds for package upload to blob storage. Valid only for MSIX and PWA packages.",

                // CustomParser never sees an empty token list: the option's arity is ExactlyOne, so
                // "--uploadTimeout" without a value fails to parse before the parser runs, and an
                // omitted option is served by DefaultValueFactory below without reaching the parser
                // at all. Without that factory, omitting the option yielded default(long) - zero -
                // which reaches BlobClientOptions.Retry.NetworkTimeout and cancels every request
                // the moment it starts. If the arity is ever relaxed to ZeroOrOne, a "no tokens"
                // branch has to come back here.
                DefaultValueFactory = _ => DefaultUploadTimeoutSeconds,
                CustomParser = result =>
                {
                    string? seconds = result.Tokens.Single().Value;
                    if (!long.TryParse(seconds, out long parsedSeconds))
                    {
                        result.AddError($"Invalid seconds value. The value must be between {MinUploadTimeoutSeconds} and {MaxUploadTimeoutSeconds}.");
                        return DefaultUploadTimeoutSeconds;
                    }
                    else if (parsedSeconds < MinUploadTimeoutSeconds || parsedSeconds > MaxUploadTimeoutSeconds)
                    {
                        result.AddError($"Invalid seconds value. The value must be between {MinUploadTimeoutSeconds} and {MaxUploadTimeoutSeconds}.");
                        return DefaultUploadTimeoutSeconds;
                    }
                    else
                    {
                        return parsedSeconds;
                    }
                }
            };
        }

        public PublishCommand()
            : base("publish", "Publishes your Application to the Microsoft Store.")
        {
            Arguments.Add(InitCommand.PathOrUrlArgument);
            Options.Add(InputDirectoryOption);
            Options.Add(AppIdOption);
            Options.Add(NoCommitOption);
            Options.Add(FlightIdOption);
            Options.Add(PackageRolloutPercentageOption);
            Options.Add(MandatoryUpdateOption);
            Options.Add(MandatoryUpdateEffectiveDateOption);
            Options.Add(PriceIdOption);
            Options.Add(UploadTimeoutOption);
            Validators.Add(ValidateMandatoryUpdate);
        }

        internal static void ValidateMandatoryUpdate(CommandResult result)
        {
            if (result.GetValue(MandatoryUpdateEffectiveDateOption) != null && result.GetValue(MandatoryUpdateOption) != true)
            {
                result.AddError("'--mandatoryUpdateEffectiveDate' requires '--mandatoryUpdate'.");
            }
        }

        public class Handler(
            IProjectConfiguratorFactory projectConfiguratorFactory,
            IStoreAPIFactory storeAPIFactory,
            TelemetryClient telemetryClient,
            IAnsiConsole ansiConsole,
            ILogger<PublishCommand.Handler> logger) : AsynchronousCommandLineAction
        {
            private readonly IProjectConfiguratorFactory _projectConfiguratorFactory = projectConfiguratorFactory ?? throw new ArgumentNullException(nameof(projectConfiguratorFactory));
            private readonly IStoreAPIFactory _storeAPIFactory = storeAPIFactory ?? throw new ArgumentNullException(nameof(storeAPIFactory));
            private readonly TelemetryClient _telemetryClient = telemetryClient ?? throw new ArgumentNullException(nameof(telemetryClient));
            private readonly IAnsiConsole _ansiConsole = ansiConsole ?? throw new ArgumentNullException(nameof(ansiConsole));
            private readonly ILogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            public override async Task<int> InvokeAsync(ParseResult parseResult, CancellationToken ct = default)
            {
                var pathOrUrl = parseResult.GetRequiredValue(InitCommand.PathOrUrlArgument);
                var appId = parseResult.GetValue(AppIdOption);
                var flightId = parseResult.GetValue(FlightIdOption);
                var packageRolloutPercentage = parseResult.GetValue(PackageRolloutPercentageOption);
                var mandatoryUpdate = parseResult.GetValue(MandatoryUpdateOption);
                var mandatoryUpdateEffectiveDate = parseResult.GetValue(MandatoryUpdateEffectiveDateOption);
                var priceId = parseResult.GetValue(PriceIdOption);
                var inputDirectory = parseResult.GetValue(InputDirectoryOption);
                var noCommit = parseResult.GetRequiredValue(NoCommitOption);
                var uploadTimeout = parseResult.GetValue(UploadTimeoutOption);

                var projectPublisher = await _projectConfiguratorFactory.FindProjectPublisherAsync(pathOrUrl, ct);

                var props = new Dictionary<string, string>();

                if (projectPublisher == null)
                {
                    _ansiConsole.WriteLine(string.Format(CultureInfo.InvariantCulture, "We could not find a project publisher for the project at '{0}'.", pathOrUrl));
                    props["ProjType"] = "NF";
                    return await _telemetryClient.TrackCommandEventAsync<Handler>(-1, props, ct);
                }

                props["ProjType"] = projectPublisher.ToString() ?? string.Empty;

                var storePackagedAPI = await _storeAPIFactory.CreatePackagedAsync(ct: ct);

                _ansiConsole.WriteLine($"This seems to be a {projectPublisher} project.");

                API.Packaged.Models.DevCenterApplication? app = null;

                if (!string.IsNullOrEmpty(appId))
                {
                    app = await _ansiConsole.Status().StartAsync("Retrieving application...", async ctx =>
                    {
                        try
                        {
                            var app = await storePackagedAPI.GetApplicationAsync(appId, ct);

                            ctx.SuccessStatus(_ansiConsole, "Ok! Found the app!");
                            return app;
                        }
                        catch (Exception)
                        {
                            ctx.ErrorStatus(_ansiConsole, "Could not retrieve your application. Please make sure you have the correct AppId.");
                            _logger.LogError("Could not find application with id '{AppId}'.", appId);
                            return null;
                        }
                    });

                    if (app == null)
                    {
                        return await _telemetryClient.TrackCommandEventAsync<Handler>(-2, props, ct);
                    }
                }

                return await _telemetryClient.TrackCommandEventAsync<Handler>(
                    await projectPublisher.PublishAsync(pathOrUrl, app, flightId, inputDirectory, noCommit, packageRolloutPercentage, mandatoryUpdate, mandatoryUpdateEffectiveDate, priceId, uploadTimeout, storePackagedAPI, ct), props, ct);
            }
        }
    }
}