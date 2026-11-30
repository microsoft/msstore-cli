// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using MSStore.API.Models;
using MSStore.API.Packaged.Models;
using MSStore.CLI.Commands;

namespace MSStore.CLI.UnitTests
{
    [TestClass]
    public class PublishCommandMandatoryUpdateUnitTests : BaseCommandLineTest
    {
        public TestContext TestContext { get; set; } = null!;

        [TestInitialize]
        public void Init()
        {
            FakeLogin();
            AddDefaultFakeAccount();
            AddFakeApps();
        }

        private Task<DevCenterSubmission?> PublishMsixAsync(params string[] extraArgs) =>
            PublishMsixAsync(null, extraArgs);

        private async Task<DevCenterSubmission?> PublishMsixAsync(PackageDeliveryOptions? existingDeliveryOptions, params string[] extraArgs)
        {
            var path = CopyFilesRecursively("MSIXProject");
            var msixPath = Path.Combine(path, "test.msix");

            AddDefaultFakeSuccessfulSubmission();

            if (existingDeliveryOptions != null)
            {
                FakeStorePackagedAPI
                    .Setup(x => x.GetSubmissionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new DevCenterSubmission
                    {
                        Id = "123456789",
                        FileUploadUrl = "https://azureblob.com/fileupload",
                        Pricing = new Pricing { PriceId = PriceIds.Free },
                        ApplicationPackages = [new ApplicationPackage { Id = "123456789", Version = "1.0.0" }],
                        PackageDeliveryOptions = existingDeliveryOptions
                    });
            }

            DevCenterSubmission? sent = null;
            FakeStorePackagedAPI
                .Setup(x => x.UpdateSubmissionAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<DevCenterSubmission>(),
                    It.IsAny<CancellationToken>()))
                .Callback<string, string, DevCenterSubmission, CancellationToken>((_, _, s, _) => sent = s)
                .ReturnsAsync((string _, string _, DevCenterSubmission s, CancellationToken _) => s);

            string[] args = ["publish", msixPath, "--appId", FakeApps[0].Id!, "--verbose", .. extraArgs];

            await ParseAndInvokeAsync(args, 0);

            return sent;
        }

        [TestMethod]
        public async Task PublishWithoutMandatoryUpdateShouldLeaveDeliveryOptionsUntouched()
        {
            var sent = await PublishMsixAsync();

            sent!.PackageDeliveryOptions.Should().BeNull();
        }

        [TestMethod]
        public async Task PublishWithMandatoryUpdateShouldMarkTheSubmissionMandatory()
        {
            var before = DateTime.UtcNow;

            var sent = await PublishMsixAsync("--mandatoryUpdate");

            sent!.PackageDeliveryOptions!.IsMandatoryUpdate.Should().BeTrue();
            sent.PackageDeliveryOptions.MandatoryUpdateEffectiveDate.Should().BeOnOrAfter(before);
        }

        [TestMethod]
        public async Task PublishWithMandatoryUpdateEffectiveDateShouldSendThatDate()
        {
            var sent = await PublishMsixAsync("--mandatoryUpdate", "--mandatoryUpdateEffectiveDate", "2030-01-02T03:04:05Z");

            sent!.PackageDeliveryOptions!.IsMandatoryUpdate.Should().BeTrue();
            sent.PackageDeliveryOptions.MandatoryUpdateEffectiveDate.Should().Be(new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        }

        [TestMethod]
        public async Task PublishWithMandatoryUpdateFalseShouldClearAnInheritedMandatoryUpdate()
        {
            var inherited = new PackageDeliveryOptions
            {
                IsMandatoryUpdate = true,
                MandatoryUpdateEffectiveDate = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc)
            };

            var sent = await PublishMsixAsync(inherited, "--mandatoryUpdate", "false");

            sent!.PackageDeliveryOptions!.IsMandatoryUpdate.Should().BeFalse();
            sent.PackageDeliveryOptions.MandatoryUpdateEffectiveDate.Should().BeNull();
        }

        private static ParseResult ParsePublish(params string[] args) =>
            new PublishCommand().Parse(args);

        [TestMethod]
        public void PublishCommandMandatoryUpdateShouldDefaultToNullWhenOmitted()
        {
            ParsePublish("publish", ".")
                .GetValue(PublishCommand.MandatoryUpdateOption)
                .Should()
                .BeNull();
        }

        [TestMethod]
        [DataRow("true", true)]
        [DataRow("false", false)]
        [DataRow("True", true)]
        public void PublishCommandMandatoryUpdateShouldParseExplicitValues(string input, bool expected)
        {
            var parseResult = ParsePublish("publish", ".", "--mandatoryUpdate", input);

            parseResult.Errors.Should().BeEmpty();
            parseResult.GetValue(PublishCommand.MandatoryUpdateOption).Should().Be(expected);
        }

        [TestMethod]
        public void PublishCommandMandatoryUpdateEffectiveDateShouldRequireMandatoryUpdate()
        {
            ParsePublish("publish", ".", "--mandatoryUpdateEffectiveDate", "2030-01-02T03:04:05Z")
                .Errors
                .Should()
                .ContainSingle()
                .Which
                .Message
                .Should()
                .Be("'--mandatoryUpdateEffectiveDate' requires '--mandatoryUpdate'.");
        }

        [TestMethod]
        public void PublishCommandMandatoryUpdateEffectiveDateShouldRejectInvalidDates()
        {
            ParsePublish("publish", ".", "--mandatoryUpdate", "--mandatoryUpdateEffectiveDate", "not-a-date")
                .Errors
                .Should()
                .NotBeEmpty();
        }
    }
}
