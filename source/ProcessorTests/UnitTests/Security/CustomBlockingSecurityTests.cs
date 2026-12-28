
using Contensive.Models.Db;
using Contensive.Processor;
using Contensive.Processor.Addons.CustomBlocking;
using Contensive.Processor.Controllers;
using Contensive.Processor.Models.Domain;
using Contensive.Processor.Tests.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using static Contensive.Processor.Tests.TestConstants;

namespace Contensive.Processor.Tests.UnitTests.Security;
//
//====================================================================================================
/// <summary>
/// Security tests for Custom Blocking registration and OTP login flows.
/// These tests verify that an attacker cannot use these unauthenticated endpoints
/// to gain access to another person's account, with special attention to admin/developer accounts.
/// </summary>
//====================================================================================================
//
[TestClass()]
public class CustomBlockingSecurityTests {
    //
    //====================================================================================================
    // Helper: create a verification record and return its encrypted token (same flow as
    // SubmitCustomBlockingEmailVerification + PageManagerController token rendering)
    //====================================================================================================
    //
    private static string createVerificationToken(CPClass cp, string email, DateTime? expires = null) {
        var record = DbBaseModel.addDefault<DbCustomBlockingVerificationEmailsModel>(cp);
        record.emailSentTo = email;
        record.name = $"Test verification for {email}";
        record.used = false;
        record.expires = expires ?? DateTime.Now.AddHours(24);
        record.requestIp = "127.0.0.1";
        record.save(cp);
        string encrypted = cp.Security.EncryptTwoWay(record.ccguid);
        var encodedBytes = System.Text.Encoding.UTF8.GetBytes(encrypted);
        return System.Convert.ToBase64String(encodedBytes);
    }
    //
    //====================================================================================================
    // Helper: create an OTP record directly in the database and return the code
    //====================================================================================================
    //
    private static string createOtpCode(CPClass cp, string email) {
        var random = new Random();
        string otpCode = random.Next(100000, 999999).ToString();
        var otpRecord = DbBaseModel.addDefault<LoginByEmailOtpModel>(cp);
        otpRecord.name = $"Test OTP for {email}";
        otpRecord.email = email;
        otpRecord.otp = otpCode;
        otpRecord.expires = DateTime.Now.AddMinutes(10);
        otpRecord.used = false;
        otpRecord.save(cp);
        return otpCode;
    }

    //
    //====================================================================================================
    //  REGISTRATION FORM TESTS
    //====================================================================================================
    //

    //
    //====================================================================================================
    /// <summary>
    /// Registration form rejects requests with no token — an attacker cannot call the
    /// endpoint directly without a valid email verification token.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_RejectsRequestWithNoToken() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange — simulate a POST with no token
            cp.Doc.SetProperty("email", "attacker@example.com");
            cp.Doc.SetProperty("firstname", "Hacker");
            cp.Doc.SetProperty("lastname", "McHack");
            cp.Doc.SetProperty("password", "hackerpass");
            cp.Doc.SetProperty("userName", "hacker");
            //
            // act
            var addon = new SubmitCustomBlockingRegistrationForm();
            var result = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
            //
            // assert
            Assert.IsNotNull(result, "Result should not be null");
            Assert.IsFalse(result.success, "Request without token should fail");
            Assert.IsTrue(result.errorMessage.Contains("token"), "Error should mention token");
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// Registration form rejects requests with an invalid/garbage token.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_RejectsInvalidToken() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange — garbage token
            cp.Doc.SetProperty("token", "not-a-valid-base64-token!!!");
            cp.Doc.SetProperty("email", "attacker@example.com");
            cp.Doc.SetProperty("firstname", "Hacker");
            cp.Doc.SetProperty("lastname", "McHack");
            cp.Doc.SetProperty("password", "hackerpass");
            //
            // act
            var addon = new SubmitCustomBlockingRegistrationForm();
            var result = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
            //
            // assert
            Assert.IsNotNull(result);
            Assert.IsFalse(result.success, "Request with invalid token should fail");
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// Registration form rejects an already-used token (single-use enforcement).
    /// A replayed token from a captured email link must not work a second time.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_RejectsReusedToken() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            PersonModel createdUser = null;
            try {
                // arrange — create a valid token for a new email
                string testEmail = $"reuse-test-{cp.Utils.GetRandomInteger()}@test.com";
                string token = createVerificationToken(cp, testEmail);
                //
                // first use should succeed
                cp.Doc.SetProperty("token", token);
                cp.Doc.SetProperty("email", testEmail);
                cp.Doc.SetProperty("firstname", "First");
                cp.Doc.SetProperty("lastname", "User");
                cp.Doc.SetProperty("password", TestController.getRandomPassword(cp));
                cp.Doc.SetProperty("userName", $"user{cp.Utils.GetRandomInteger()}");
                var addon = new SubmitCustomBlockingRegistrationForm();
                var result1 = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
                Assert.IsTrue(result1.success, "First use of token should succeed");
                createdUser = DbBaseModel.create<PersonModel>(cp, cp.User.Id);
                //
                // second use — same token should be rejected
                cp.User.Logout();
                cp.Doc.SetProperty("token", token);
                cp.Doc.SetProperty("email", testEmail);
                cp.Doc.SetProperty("firstname", "Second");
                cp.Doc.SetProperty("lastname", "Attempt");
                cp.Doc.SetProperty("password", "attackerpass");
                var result2 = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
                //
                // assert
                Assert.IsFalse(result2.success, "Reused token should be rejected");
                Assert.IsTrue(result2.errorMessage.Contains("already been used"), "Error should indicate token was already used");
            } finally {
                if (createdUser != null && createdUser.id > 0) {
                    DbBaseModel.delete<PersonModel>(cp, createdUser.id);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// CRITICAL: An attacker who submits a token for an admin's email address must NOT
    /// gain access to that admin account. The registration form blocks admin/developer accounts.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_BlocksAdminAccountTakeover() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            PersonModel adminUser = null;
            try {
                // arrange — create an admin user
                string adminEmail = $"admin-{cp.Utils.GetRandomInteger()}@test.com";
                adminUser = DbBaseModel.addDefault<PersonModel>(cp);
                adminUser.name = "Test Admin";
                adminUser.email = adminEmail;
                adminUser.admin = true;
                adminUser.save(cp);
                //
                // create a valid token for the admin's email (simulating attacker who controls token)
                string token = createVerificationToken(cp, adminEmail);
                cp.User.Logout();
                //
                // act — attacker tries to use the token to access the admin account
                cp.Doc.SetProperty("token", token);
                cp.Doc.SetProperty("email", adminEmail);
                cp.Doc.SetProperty("firstname", "Hacker");
                cp.Doc.SetProperty("lastname", "McHack");
                cp.Doc.SetProperty("password", "hackerpass");
                cp.Doc.SetProperty("userName", "hacker");
                var addon = new SubmitCustomBlockingRegistrationForm();
                var result = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
                //
                // assert — must fail
                Assert.IsFalse(result.success, "Registration form must block admin account access");
                Assert.IsTrue(result.errorMessage.Contains("Admin and developer"), "Error should indicate admin/developer block");
                //
                // verify admin's password was NOT changed
                var adminAfter = DbBaseModel.create<PersonModel>(cp, adminUser.id);
                Assert.AreNotEqual("hackerpass", adminAfter.password, "Admin password must NOT be overwritten");
                //
                // verify the attacker is NOT logged in as admin
                Assert.AreNotEqual(adminUser.id, cp.User.Id, "Attacker should NOT be logged in as admin");
            } finally {
                if (adminUser != null && adminUser.id > 0) {
                    DbBaseModel.delete<PersonModel>(cp, adminUser.id);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// CRITICAL: Same test for developer accounts — must also be blocked.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_BlocksDeveloperAccountTakeover() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            PersonModel devUser = null;
            try {
                // arrange — create a developer user
                string devEmail = $"dev-{cp.Utils.GetRandomInteger()}@test.com";
                devUser = DbBaseModel.addDefault<PersonModel>(cp);
                devUser.name = "Test Developer";
                devUser.email = devEmail;
                devUser.developer = true;
                devUser.save(cp);
                //
                string token = createVerificationToken(cp, devEmail);
                cp.User.Logout();
                //
                // act
                cp.Doc.SetProperty("token", token);
                cp.Doc.SetProperty("email", devEmail);
                cp.Doc.SetProperty("firstname", "Hacker");
                cp.Doc.SetProperty("lastname", "McHack");
                cp.Doc.SetProperty("password", "hackerpass");
                var addon = new SubmitCustomBlockingRegistrationForm();
                var result = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
                //
                // assert
                Assert.IsFalse(result.success, "Registration form must block developer account access");
                Assert.IsTrue(result.errorMessage.Contains("Admin and developer"), "Error should indicate admin/developer block");
                Assert.AreNotEqual(devUser.id, cp.User.Id, "Attacker should NOT be logged in as developer");
            } finally {
                if (devUser != null && devUser.id > 0) {
                    DbBaseModel.delete<PersonModel>(cp, devUser.id);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// When a valid token is used for an existing non-admin user, the user is logged in
    /// but their existing password, name, and username are NOT overwritten by POST data.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_DoesNotOverwriteExistingUserCredentials() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            PersonModel existingUser = null;
            try {
                // arrange — create an existing regular user with a known password
                string existingEmail = $"existing-{cp.Utils.GetRandomInteger()}@test.com";
                string originalPassword = TestController.getRandomPassword(cp);
                existingUser = DbBaseModel.addDefault<PersonModel>(cp);
                existingUser.name = "Original Name";
                existingUser.firstName = "Original";
                existingUser.lastName = "Name";
                existingUser.email = existingEmail;
                existingUser.username = "originaluser";
                existingUser.save(cp);
                AuthController.trySetPassword(cp, originalPassword, existingUser);
                //
                // reload to capture the hashed password
                existingUser = DbBaseModel.create<PersonModel>(cp, existingUser.id);
                string originalHashedPassword = existingUser.password;
                //
                string token = createVerificationToken(cp, existingEmail);
                cp.User.Logout();
                //
                // act — submit with different name/password
                cp.Doc.SetProperty("token", token);
                cp.Doc.SetProperty("email", existingEmail);
                cp.Doc.SetProperty("firstname", "Hacker");
                cp.Doc.SetProperty("lastname", "McHack");
                cp.Doc.SetProperty("password", "hackerpass");
                cp.Doc.SetProperty("userName", "hackerusername");
                var addon = new SubmitCustomBlockingRegistrationForm();
                var result = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
                //
                // assert — should succeed (non-admin login)
                Assert.IsTrue(result.success, "Login for existing non-admin user should succeed");
                //
                // verify no fields were overwritten
                var userAfter = DbBaseModel.create<PersonModel>(cp, existingUser.id);
                Assert.AreEqual("Original", userAfter.firstName, "Existing user's firstName should NOT be overwritten");
                Assert.AreEqual("Name", userAfter.lastName, "Existing user's lastName should NOT be overwritten");
                Assert.AreEqual("originaluser", userAfter.username, "Existing user's username should NOT be overwritten");
                Assert.AreEqual(originalHashedPassword, userAfter.password, "Existing user's password should NOT be overwritten");
            } finally {
                if (existingUser != null && existingUser.id > 0) {
                    DbBaseModel.delete<PersonModel>(cp, existingUser.id);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// The server ignores the email from the POST body and uses only the email from the
    /// server-side verification record. An attacker cannot substitute a different email.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_IgnoresPostEmail() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            PersonModel adminUser = null;
            try {
                // arrange — create an admin user
                string adminEmail = $"admin-post-{cp.Utils.GetRandomInteger()}@test.com";
                adminUser = DbBaseModel.addDefault<PersonModel>(cp);
                adminUser.name = "Admin Target";
                adminUser.email = adminEmail;
                adminUser.admin = true;
                adminUser.save(cp);
                //
                // create a token for a DIFFERENT (safe) email
                string safeEmail = $"safe-{cp.Utils.GetRandomInteger()}@test.com";
                string token = createVerificationToken(cp, safeEmail);
                cp.User.Logout();
                //
                // act — attacker sends the admin's email in POST but uses a token for a different email
                cp.Doc.SetProperty("token", token);
                cp.Doc.SetProperty("email", adminEmail);
                cp.Doc.SetProperty("firstname", "Hacker");
                cp.Doc.SetProperty("lastname", "McHack");
                cp.Doc.SetProperty("password", TestController.getRandomPassword(cp));
                cp.Doc.SetProperty("userName", $"hacker{cp.Utils.GetRandomInteger()}");
                var addon = new SubmitCustomBlockingRegistrationForm();
                var result = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
                //
                // assert — the registration should succeed but for the SAFE email, not the admin email
                Assert.IsTrue(result.success, "Registration should succeed for the token's email");
                //
                // verify the logged-in user does NOT have the admin's email
                var loggedInUser = DbBaseModel.create<PersonModel>(cp, cp.User.Id);
                Assert.AreEqual(safeEmail, loggedInUser.email, "Logged-in user should have the token's email, not the POST email");
                Assert.IsFalse(loggedInUser.admin, "Logged-in user should NOT be an admin");
                //
                // cleanup the new user
                DbBaseModel.delete<PersonModel>(cp, loggedInUser.id);
            } finally {
                if (adminUser != null && adminUser.id > 0) {
                    DbBaseModel.delete<PersonModel>(cp, adminUser.id);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// Valid registration for a new user succeeds and creates a proper account.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_NewUserSucceeds() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            int createdUserId = 0;
            try {
                // arrange
                string newEmail = $"newuser-{cp.Utils.GetRandomInteger()}@test.com";
                string token = createVerificationToken(cp, newEmail);
                cp.User.Logout();
                //
                cp.Doc.SetProperty("token", token);
                cp.Doc.SetProperty("email", newEmail);
                cp.Doc.SetProperty("firstname", "Jane");
                cp.Doc.SetProperty("lastname", "Doe");
                cp.Doc.SetProperty("password", TestController.getRandomPassword(cp));
                cp.Doc.SetProperty("userName", $"janedoe{cp.Utils.GetRandomInteger()}");
                //
                // act
                var addon = new SubmitCustomBlockingRegistrationForm();
                var result = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
                //
                // assert
                Assert.IsTrue(result.success, "New user registration should succeed");
                Assert.IsTrue(cp.User.IsAuthenticated, "User should be authenticated after registration");
                createdUserId = cp.User.Id;
                var newUser = DbBaseModel.create<PersonModel>(cp, createdUserId);
                Assert.AreEqual(newEmail, newUser.email);
                Assert.AreEqual("Jane", newUser.firstName);
                Assert.AreEqual("Doe", newUser.lastName);
                Assert.IsFalse(newUser.admin, "New user should not be admin");
                Assert.IsFalse(newUser.developer, "New user should not be developer");
            } finally {
                if (createdUserId > 0) {
                    DbBaseModel.delete<PersonModel>(cp, createdUserId);
                }
            }
        }
    }

    //
    //====================================================================================================
    //  OTP LOGIN TESTS (EXISTING USER)
    //====================================================================================================
    //

    //
    //====================================================================================================
    /// <summary>
    /// CRITICAL: OTP login blocks admin accounts — an attacker with a valid OTP code
    /// for an admin's email must NOT be able to log in as that admin.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_OtpLogin_BlocksAdminAccount() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            PersonModel adminUser = null;
            try {
                // arrange — create admin user and an OTP code for their email
                string adminEmail = $"admin-otp-{cp.Utils.GetRandomInteger()}@test.com";
                adminUser = DbBaseModel.addDefault<PersonModel>(cp);
                adminUser.name = "OTP Admin";
                adminUser.email = adminEmail;
                adminUser.admin = true;
                adminUser.save(cp);
                //
                string otpCode = createOtpCode(cp, adminEmail);
                cp.User.Logout();
                //
                // act
                cp.Doc.SetProperty("email", adminEmail);
                cp.Doc.SetProperty("otp", otpCode);
                var addon = new SubmitLoginByEmailOtp();
                var result = addon.Execute(cp) as SubmitLoginByEmailOtp.SubmitLoginByEmailOtpResult;
                //
                // assert
                Assert.IsFalse(result.success, "OTP login must block admin accounts");
                Assert.IsTrue(result.errorMessage.Contains("Admin and developer"), "Error should indicate admin/developer block");
                Assert.AreNotEqual(adminUser.id, cp.User.Id, "Attacker should NOT be logged in as admin");
            } finally {
                if (adminUser != null && adminUser.id > 0) {
                    DbBaseModel.delete<PersonModel>(cp, adminUser.id);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// OTP login blocks developer accounts.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_OtpLogin_BlocksDeveloperAccount() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            PersonModel devUser = null;
            try {
                // arrange
                string devEmail = $"dev-otp-{cp.Utils.GetRandomInteger()}@test.com";
                devUser = DbBaseModel.addDefault<PersonModel>(cp);
                devUser.name = "OTP Developer";
                devUser.email = devEmail;
                devUser.developer = true;
                devUser.save(cp);
                //
                string otpCode = createOtpCode(cp, devEmail);
                cp.User.Logout();
                //
                // act
                cp.Doc.SetProperty("email", devEmail);
                cp.Doc.SetProperty("otp", otpCode);
                var addon = new SubmitLoginByEmailOtp();
                var result = addon.Execute(cp) as SubmitLoginByEmailOtp.SubmitLoginByEmailOtpResult;
                //
                // assert
                Assert.IsFalse(result.success, "OTP login must block developer accounts");
                Assert.IsTrue(result.errorMessage.Contains("Admin and developer"));
                Assert.AreNotEqual(devUser.id, cp.User.Id, "Attacker should NOT be logged in as developer");
            } finally {
                if (devUser != null && devUser.id > 0) {
                    DbBaseModel.delete<PersonModel>(cp, devUser.id);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// OTP login rejects an invalid code — brute force attempt should fail.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_OtpLogin_RejectsInvalidCode() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            PersonModel testUser = null;
            try {
                // arrange
                string testEmail = $"user-otp-{cp.Utils.GetRandomInteger()}@test.com";
                testUser = DbBaseModel.addDefault<PersonModel>(cp);
                testUser.name = "OTP Test User";
                testUser.email = testEmail;
                testUser.save(cp);
                //
                createOtpCode(cp, testEmail);
                cp.User.Logout();
                //
                // act — submit with wrong code
                cp.Doc.SetProperty("email", testEmail);
                cp.Doc.SetProperty("otp", "000000");
                var addon = new SubmitLoginByEmailOtp();
                var result = addon.Execute(cp) as SubmitLoginByEmailOtp.SubmitLoginByEmailOtpResult;
                //
                // assert
                Assert.IsFalse(result.success, "Invalid OTP code should be rejected");
                Assert.AreNotEqual(testUser.id, cp.User.Id, "User should NOT be logged in with wrong code");
            } finally {
                if (testUser != null && testUser.id > 0) {
                    DbBaseModel.delete<PersonModel>(cp, testUser.id);
                }
            }
        }
    }

    //
    //====================================================================================================
    //  OTP NEW USER REGISTRATION TESTS
    //====================================================================================================
    //

    //
    //====================================================================================================
    /// <summary>
    /// CRITICAL: OTP new user registration blocks admin accounts — if an admin's email
    /// somehow matches during the flow, the admin guard must prevent login.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_OtpNewUser_BlocksAdminAccount() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            PersonModel adminUser = null;
            try {
                // arrange — create admin user
                string adminEmail = $"admin-otp-new-{cp.Utils.GetRandomInteger()}@test.com";
                adminUser = DbBaseModel.addDefault<PersonModel>(cp);
                adminUser.name = "OTP New Admin";
                adminUser.email = adminEmail;
                adminUser.admin = true;
                adminUser.save(cp);
                //
                string otpCode = createOtpCode(cp, adminEmail);
                cp.User.Logout();
                //
                // act
                cp.Doc.SetProperty("email", adminEmail);
                cp.Doc.SetProperty("otp", otpCode);
                cp.Doc.SetProperty("firstname", "Hacker");
                cp.Doc.SetProperty("lastname", "McHack");
                var addon = new SubmitLoginByEmailNewUserOtp();
                var result = addon.Execute(cp) as SubmitLoginByEmailNewUserOtp.SubmitLoginByEmailNewUserOtpResult;
                //
                // assert
                Assert.IsFalse(result.success, "OTP new user flow must block admin accounts");
                Assert.IsTrue(result.errorMessage.Contains("Admin and developer"));
                Assert.AreNotEqual(adminUser.id, cp.User.Id, "Attacker should NOT be logged in as admin");
            } finally {
                if (adminUser != null && adminUser.id > 0) {
                    DbBaseModel.delete<PersonModel>(cp, adminUser.id);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// OTP new user registration blocks developer accounts.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_OtpNewUser_BlocksDeveloperAccount() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            PersonModel devUser = null;
            try {
                // arrange
                string devEmail = $"dev-otp-new-{cp.Utils.GetRandomInteger()}@test.com";
                devUser = DbBaseModel.addDefault<PersonModel>(cp);
                devUser.name = "OTP New Developer";
                devUser.email = devEmail;
                devUser.developer = true;
                devUser.save(cp);
                //
                string otpCode = createOtpCode(cp, devEmail);
                cp.User.Logout();
                //
                // act
                cp.Doc.SetProperty("email", devEmail);
                cp.Doc.SetProperty("otp", otpCode);
                cp.Doc.SetProperty("firstname", "Hacker");
                cp.Doc.SetProperty("lastname", "McHack");
                var addon = new SubmitLoginByEmailNewUserOtp();
                var result = addon.Execute(cp) as SubmitLoginByEmailNewUserOtp.SubmitLoginByEmailNewUserOtpResult;
                //
                // assert
                Assert.IsFalse(result.success, "OTP new user flow must block developer accounts");
                Assert.IsTrue(result.errorMessage.Contains("Admin and developer"));
                Assert.AreNotEqual(devUser.id, cp.User.Id, "Attacker should NOT be logged in as developer");
            } finally {
                if (devUser != null && devUser.id > 0) {
                    DbBaseModel.delete<PersonModel>(cp, devUser.id);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// OTP new user registration rejects requests with an invalid OTP code.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_OtpNewUser_RejectsInvalidCode() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange
            string testEmail = $"newuser-otp-{cp.Utils.GetRandomInteger()}@test.com";
            createOtpCode(cp, testEmail);
            cp.User.Logout();
            //
            // act — wrong code
            cp.Doc.SetProperty("email", testEmail);
            cp.Doc.SetProperty("otp", "000000");
            cp.Doc.SetProperty("firstname", "Test");
            cp.Doc.SetProperty("lastname", "User");
            var addon = new SubmitLoginByEmailNewUserOtp();
            var result = addon.Execute(cp) as SubmitLoginByEmailNewUserOtp.SubmitLoginByEmailNewUserOtpResult;
            //
            // assert
            Assert.IsFalse(result.success, "Invalid OTP code should be rejected");
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// OTP new user registration requires first and last name — missing names must fail.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_OtpNewUser_RequiresName() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange
            string testEmail = $"noname-otp-{cp.Utils.GetRandomInteger()}@test.com";
            string otpCode = createOtpCode(cp, testEmail);
            cp.User.Logout();
            //
            // act — missing first and last name
            cp.Doc.SetProperty("email", testEmail);
            cp.Doc.SetProperty("otp", otpCode);
            cp.Doc.SetProperty("firstname", "");
            cp.Doc.SetProperty("lastname", "");
            var addon = new SubmitLoginByEmailNewUserOtp();
            var result = addon.Execute(cp) as SubmitLoginByEmailNewUserOtp.SubmitLoginByEmailNewUserOtpResult;
            //
            // assert
            Assert.IsFalse(result.success, "Registration without name should fail");
            Assert.IsTrue(result.errorMessage.Contains("name"), "Error should mention name requirement");
        }
    }

    //
    //====================================================================================================
    //  EMAIL VERIFICATION ENDPOINT TESTS
    //====================================================================================================
    //

    //
    //====================================================================================================
    /// <summary>
    /// Email verification rejects invalid email format (not a valid address).
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_EmailVerification_RejectsInvalidEmailFormat() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange -- invalid email format
            cp.Doc.SetProperty("email", "not-an-email");
            //
            // act
            var addon = new SubmitCustomBlockingEmailVerification();
            var result = addon.Execute(cp) as SubmitCustomBlockingEmailVerification.SubmitCustomBlockingEmailVerificationReturnObj;
            //
            // assert
            Assert.IsNotNull(result);
            Assert.IsFalse(result.success, "Invalid email format should be rejected");
            Assert.IsTrue(result.errorMessage.Contains("valid email"), "Error should mention valid email");
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// Email verification rejects empty email.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_EmailVerification_RejectsBlankEmail() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange -- empty email
            cp.Doc.SetProperty("email", "");
            //
            // act
            var addon = new SubmitCustomBlockingEmailVerification();
            var result = addon.Execute(cp) as SubmitCustomBlockingEmailVerification.SubmitCustomBlockingEmailVerificationReturnObj;
            //
            // assert
            Assert.IsNotNull(result);
            Assert.IsFalse(result.success, "Blank email should be rejected");
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// Email verification rate limits by email address. After exceeding the per-email
    /// threshold, further requests for the same email are rejected.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_EmailVerification_RateLimitsByEmail() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange -- set a low rate limit for testing and seed records
            string testEmail = $"ratelimit-{cp.Utils.GetRandomInteger()}@test.com";
            int rateLimit = cp.Site.GetInteger("VerificationMaxSendsPerHour", 5);
            //
            // seed the database with enough recent verification records to hit the limit
            for (int i = 0; i < rateLimit; i++) {
                var record = DbBaseModel.addDefault<DbCustomBlockingVerificationEmailsModel>(cp);
                record.emailSentTo = testEmail;
                record.name = $"Rate limit seed {i}";
                record.used = false;
                record.expires = DateTime.Now.AddHours(24);
                record.requestIp = "127.0.0.1";
                record.save(cp);
            }
            //
            // act -- the next request should be rate limited
            cp.Doc.SetProperty("email", testEmail);
            var addon = new SubmitCustomBlockingEmailVerification();
            var result = addon.Execute(cp) as SubmitCustomBlockingEmailVerification.SubmitCustomBlockingEmailVerificationReturnObj;
            //
            // assert
            Assert.IsNotNull(result);
            Assert.IsFalse(result.success, "Request exceeding email rate limit should be rejected");
            Assert.IsTrue(result.errorMessage.Contains("Too many"), "Error should mention rate limiting");
        }
    }

    //
    //====================================================================================================
    // Helper: save login code records without sending an email
    //====================================================================================================
    //
    private static void seedOtpRecords(CPClass cp, int count, string email, string requestIp, DateTime dateAdded) {
        for (int i = 0; i < count; i++) {
            var record = DbBaseModel.addDefault<LoginByEmailOtpModel>(cp);
            record.name = $"Rate limit seed {i}";
            record.email = email;
            record.otp = "000000";
            record.used = true;
            record.expires = DateTime.Now.AddMinutes(10);
            record.requestIp = requestIp;
            record.dateAdded = dateAdded;
            record.save(cp);
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// Login code emails are limited by email address, also when Sql Server is in another time zone.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_LoginByEmailOtp_RateLimitsByEmail() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange
            string testEmail = $"otplimit-{cp.Utils.GetRandomInteger()}@test.com";
            seedOtpRecords(cp, OtpVerifyPolicy.getLimit(cp.Site.GetInteger("OtpMaxSendsPerHour", OtpVerifyPolicy.defaultMaxSendsPerHour), OtpVerifyPolicy.defaultMaxSendsPerHour), testEmail, "127.0.0.1", DateTime.Now);
            //
            // act
            var result = LoginByEmailOtpController.createAndSendOtp(cp, testEmail);
            //
            // assert
            Assert.IsFalse(result.success, "Request exceeding the login code rate limit should be rejected");
            Assert.IsTrue(result.rateLimited, "Result should be rate limited");
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// Login code emails are limited by IP address for one hour. Older records do not count.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_LoginByEmailOtp_RateLimitsByIp_ForOneHour() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange -- not a real address, so other tests do not count
            string testIp = $"test-{cp.Utils.GetRandomInteger()}";
            int rateLimit = OtpVerifyPolicy.getLimit(cp.Site.GetInteger("OtpMaxSendsPerIpPerHour", OtpVerifyPolicy.defaultMaxSendsPerIpPerHour), OtpVerifyPolicy.defaultMaxSendsPerIpPerHour);
            //
            // act and assert -- too old to count
            seedOtpRecords(cp, rateLimit, "otpiplimit@test.com", testIp, DateTime.Now.AddMinutes(-65));
            Assert.IsFalse(LoginByEmailOtpController.isIpRateLimited(cp, testIp), "Records over an hour old should not count");
            //
            // -- inside the hour
            seedOtpRecords(cp, rateLimit, "otpiplimit@test.com", testIp, DateTime.Now.AddMinutes(-55));
            Assert.IsTrue(LoginByEmailOtpController.isIpRateLimited(cp, testIp), "Records inside the hour should count");
        }
    }

    //
    //====================================================================================================
    //  TOKEN EXPIRATION TESTS
    //====================================================================================================
    //

    //
    //====================================================================================================
    /// <summary>
    /// Registration form rejects an expired verification token.
    /// An old captured token must not work after the 24-hour window.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_RejectsExpiredToken() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange -- create a token that expired 1 hour ago
            string testEmail = $"expired-{cp.Utils.GetRandomInteger()}@test.com";
            string token = createVerificationToken(cp, testEmail, DateTime.Now.AddHours(-1));
            cp.User.Logout();
            //
            // act
            cp.Doc.SetProperty("token", token);
            cp.Doc.SetProperty("email", testEmail);
            cp.Doc.SetProperty("firstname", "Test");
            cp.Doc.SetProperty("lastname", "User");
            cp.Doc.SetProperty("password", TestController.getRandomPassword(cp));
            cp.Doc.SetProperty("userName", $"testuser{cp.Utils.GetRandomInteger()}");
            var addon = new SubmitCustomBlockingRegistrationForm();
            var result = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
            //
            // assert
            Assert.IsNotNull(result);
            Assert.IsFalse(result.success, "Expired token should be rejected");
            Assert.IsTrue(result.errorMessage.Contains("expired"), "Error should mention expiration");
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// Registration form accepts a valid non-expired token (normal happy path with expiration).
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_AcceptsValidNonExpiredToken() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            int createdUserId = 0;
            try {
                // arrange -- token that expires in 24 hours (future)
                string testEmail = $"valid-{cp.Utils.GetRandomInteger()}@test.com";
                string token = createVerificationToken(cp, testEmail, DateTime.Now.AddHours(24));
                cp.User.Logout();
                //
                cp.Doc.SetProperty("token", token);
                cp.Doc.SetProperty("email", testEmail);
                cp.Doc.SetProperty("firstname", "Valid");
                cp.Doc.SetProperty("lastname", "User");
                cp.Doc.SetProperty("password", TestController.getRandomPassword(cp));
                cp.Doc.SetProperty("userName", $"validuser{cp.Utils.GetRandomInteger()}");
                //
                // act
                var addon = new SubmitCustomBlockingRegistrationForm();
                var result = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
                //
                // assert
                Assert.IsTrue(result.success, "Valid non-expired token should succeed");
                createdUserId = cp.User.Id;
            } finally {
                if (createdUserId > 0) {
                    DbBaseModel.delete<PersonModel>(cp, createdUserId);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// Legacy verification records created before the expires field was added (DateTime.MinValue)
    /// should still be accepted for backward compatibility.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_Registration_AcceptsLegacyTokenWithoutExpiration() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            int createdUserId = 0;
            try {
                // arrange -- create a record with default DateTime (simulating pre-migration record)
                string testEmail = $"legacy-{cp.Utils.GetRandomInteger()}@test.com";
                var record = DbBaseModel.addDefault<DbCustomBlockingVerificationEmailsModel>(cp);
                record.emailSentTo = testEmail;
                record.name = $"Legacy verification for {testEmail}";
                record.used = false;
                // expires left at default DateTime.MinValue (legacy behavior)
                record.save(cp);
                string encrypted = cp.Security.EncryptTwoWay(record.ccguid);
                var encodedBytes = System.Text.Encoding.UTF8.GetBytes(encrypted);
                string token = System.Convert.ToBase64String(encodedBytes);
                cp.User.Logout();
                //
                cp.Doc.SetProperty("token", token);
                cp.Doc.SetProperty("email", testEmail);
                cp.Doc.SetProperty("firstname", "Legacy");
                cp.Doc.SetProperty("lastname", "User");
                cp.Doc.SetProperty("password", TestController.getRandomPassword(cp));
                cp.Doc.SetProperty("userName", $"legacyuser{cp.Utils.GetRandomInteger()}");
                //
                // act
                var addon = new SubmitCustomBlockingRegistrationForm();
                var result = addon.Execute(cp) as SubmitCustomBlockingRegistrationForm.SubmitCustomBlockingRegistrationReturnObj;
                //
                // assert -- legacy tokens without expiration should still work
                Assert.IsTrue(result.success, "Legacy token without expiration should succeed");
                createdUserId = cp.User.Id;
            } finally {
                if (createdUserId > 0) {
                    DbBaseModel.delete<PersonModel>(cp, createdUserId);
                }
            }
        }
    }

    //
    //====================================================================================================
    /// <summary>
    /// The email verification step should NOT create a user record before the email is verified.
    /// Ghost account prevention: calling SubmitCustomBlockingEmailVerification with a new email
    /// must not insert a row into ccmembers.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void Security_EmailVerification_DoesNotCreateUserBeforeVerification() {
        HttpContextModel httpContext = new HttpContextModel();
        using (CPClass cp = new(testAppName, httpContext)) {
            // arrange -- use a unique email that does not exist in ccmembers
            string testEmail = $"ghost-{cp.Utils.GetRandomInteger()}@test.com";
            //
            // verify no user exists with this email before the test
            int userCountBefore = 0;
            using (var cs = cp.CSNew()) {
                if (cs.OpenSQL($"select count(*) as cnt from ccmembers where email={cp.Db.EncodeSQLText(testEmail)}")) {
                    userCountBefore = cs.GetInteger("cnt");
                }
            }
            Assert.AreEqual(0, userCountBefore, "No user should exist before test");
            //
            // act -- call the email verification addon
            cp.Doc.SetProperty("email", testEmail);
            var addon = new SubmitCustomBlockingEmailVerification();
            addon.Execute(cp);
            //
            // assert -- no user should have been created
            int userCountAfter = 0;
            using (var cs = cp.CSNew()) {
                if (cs.OpenSQL($"select count(*) as cnt from ccmembers where email={cp.Db.EncodeSQLText(testEmail)}")) {
                    userCountAfter = cs.GetInteger("cnt");
                }
            }
            Assert.AreEqual(0, userCountAfter, "No user should be created before email is verified");
        }
    }
}
