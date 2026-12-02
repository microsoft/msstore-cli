// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using MSStore.API.Packaged.Models;
using MSStore.CLI.Helpers;

namespace MSStore.CLI.UnitTests
{
    [TestClass]
    public class MarkReplacedPackagesUnitTests
    {
        [TestMethod]
        public void ReplacesOnePackageWithTheSameExtensionByDefault()
        {
            var msix1 = Package("old1.msix");
            var msix2 = Package("old2.msix");
            var appx = Package("old.appx");
            var packages = new List<ApplicationPackage> { msix1, msix2, appx };

            var replaced = IStorePackagedAPIExtensions.MarkReplacedPackages(packages, [new FileInfo("new.msix")], replaceAll: false);

            replaced.Should().Equal(msix1);
            msix1.FileStatus.Should().Be(FileStatus.PendingDelete);
            msix2.FileStatus.Should().Be(FileStatus.Uploaded);
            appx.FileStatus.Should().Be(FileStatus.Uploaded);
        }

        [TestMethod]
        public void RemovesEachPendingUploadWithTheSameExtensionByDefault()
        {
            var packages = new List<ApplicationPackage>
            {
                Package("pending1.msix", FileStatus.PendingUpload),
                Package("pending2.msix", FileStatus.PendingUpload),
            };

            IStorePackagedAPIExtensions.MarkReplacedPackages(packages, [new FileInfo("new1.msix"), new FileInfo("new2.msix")], replaceAll: false);

            packages.Should().BeEmpty();
        }

        [TestMethod]
        public void ReplaceAllRemovesEveryExistingPackage()
        {
            var packages = Enumerable.Range(0, 30).Select(i => Package($"old_{i}.msix")).ToList();
            packages.Add(Package("old.appx"));
            packages.Add(Package("pending.msix", FileStatus.PendingUpload));

            var replaced = IStorePackagedAPIExtensions.MarkReplacedPackages(packages, [new FileInfo("new.msixbundle")], replaceAll: true);

            replaced.Should().HaveCount(31);
            packages.Should().HaveCount(31);
            packages.Should().OnlyContain(p => p.FileStatus == FileStatus.PendingDelete);
        }

        private static ApplicationPackage Package(string fileName, FileStatus status = FileStatus.Uploaded)
            => new() { FileName = fileName, FileStatus = status };
    }
}
