using Contensive.Processor.Controllers.Build;
using Contensive.Processor.Models.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests {
    /// <summary>
    /// which collection install results stop a data migration step
    /// </summary>
    [TestClass]
    public class MigrationInstallFailureTests {
        private static string failure(bool downloaded, ErrorReturnModel error) => BuildDataMigrationController.getInstallFailure(downloaded, error, "Test");
        //
        [TestMethod]
        public void install_passes() => Assert.AreEqual("", failure(true, new ErrorReturnModel()));
        //
        [TestMethod]
        public void notUpdateableCollection_passes() {
            var error = new ErrorReturnModel();
            error.errors.Add("the current collection is marked not-updateable");
            Assert.AreEqual("", failure(true, error));
        }
        //
        [TestMethod]
        public void failedInstall_fails() {
            var error = new ErrorReturnModel { installFailed = true };
            error.errors.Add("the reason");
            StringAssert.Contains(failure(true, error), "the reason");
        }
        //
        [TestMethod]
        public void notOfferedByLibrary_passes() {
            var error = new ErrorReturnModel();
            error.warnings.Add("not found in the collection library");
            Assert.AreEqual("", failure(false, error));
        }
        //
        [TestMethod]
        public void failedDownload_fails() => Assert.AreNotEqual("", failure(false, new ErrorReturnModel()));
        //
        [TestMethod]
        public void failedDependencyDownload_fails() {
            var error = new ErrorReturnModel { downloadFailed = true };
            error.warnings.Add("issue installing dependency");
            StringAssert.Contains(failure(true, error), "issue installing dependency");
        }
        //
        [TestMethod]
        public void dependencyNotOfferedByLibrary_passes() {
            var error = new ErrorReturnModel();
            error.warnings.Add("not found in the collection library");
            error.errors.Add("resource folder could not be found");
            Assert.AreEqual("", failure(true, error));
        }
    }
}
