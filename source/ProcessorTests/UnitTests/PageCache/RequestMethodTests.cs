using Contensive.Processor.Controllers;
using Contensive.Processor.Models.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Contensive.Processor.Tests.TestConstants;

namespace Contensive.Processor.Tests.UnitTests.PageCache;
//
//====================================================================================================
/// <summary>
/// Page cache step 1: WebServerController.requestMethod reads the REQUEST_METHOD server variable for both hosts.
/// The pure tests need no database. The CPClass tests need the "test" app like the other ProcessorTests.
/// </summary>
[TestClass()]
public class RequestMethodTests {
    //
    // -- IIS shape: ConfigurationClass (iisDefaultSite) copies every IIS server variable, REQUEST_METHOD included, upper case
    private static HttpContextModel iisShape(string method) {
        var context = new HttpContextModel();
        context.Request.RawUrl = "/";
        context.Request.ServerVariables.Add("SERVER_NAME", "example.com");
        context.Request.ServerVariables.Add("SCRIPT_NAME", "/default.aspx");
        context.Request.ServerVariables.Add("REQUEST_METHOD", method);
        context.Request.ServerVariables.Add("HTTP_USER_AGENT", "Mozilla/5.0");
        return context;
    }
    //
    // -- WebApi shape: ConfigurationClass (WebApi) creates a fixed set of server variables, now including REQUEST_METHOD from HttpRequest.Method
    private static HttpContextModel webApiShape(string method) {
        var context = new HttpContextModel();
        context.Request.RawUrl = "/";
        context.Request.ServerVariables.Add("SCRIPT_NAME", "/");
        context.Request.ServerVariables.Add("SERVER_NAME", "example.com");
        context.Request.ServerVariables.Add("HTTP_REFERER", "");
        context.Request.ServerVariables.Add("SERVER_PORT_SECURE", "true");
        context.Request.ServerVariables.Add("HTTP_X_FORWARDED_FOR", null);
        context.Request.ServerVariables.Add("REMOTE_ADDR", "127.0.0.1");
        context.Request.ServerVariables.Add("HTTP_USER_AGENT", "Mozilla/5.0");
        context.Request.ServerVariables.Add("HTTP_ACCEPT_LANGUAGE", "en-US");
        context.Request.ServerVariables.Add("REQUEST_METHOD", method);
        return context;
    }
    //
    [TestMethod]
    public void RequestMethod_IisShape_Get() {
        Assert.AreEqual("GET", WebServerController.getRequestMethod(iisShape("GET")));
    }
    //
    [TestMethod]
    public void RequestMethod_IisShape_Post() {
        Assert.AreEqual("POST", WebServerController.getRequestMethod(iisShape("POST")));
    }
    //
    [TestMethod]
    public void RequestMethod_WebApiShape_Get() {
        Assert.AreEqual("GET", WebServerController.getRequestMethod(webApiShape("GET")));
    }
    //
    [TestMethod]
    public void RequestMethod_WebApiShape_Head() {
        Assert.AreEqual("HEAD", WebServerController.getRequestMethod(webApiShape("HEAD")));
    }
    //
    [TestMethod]
    public void RequestMethod_LowerCase_IsUpperCased() {
        Assert.AreEqual("GET", WebServerController.getRequestMethod(webApiShape("get")));
    }
    //
    [TestMethod]
    public void RequestMethod_Missing_IsEmpty() {
        // -- an older WebApi host without REQUEST_METHOD: empty, so the page cache treats the request as not a GET (fail closed)
        var context = new HttpContextModel();
        context.Request.ServerVariables.Add("SERVER_NAME", "example.com");
        Assert.AreEqual("", WebServerController.getRequestMethod(context));
    }
    //
    [TestMethod]
    public void RequestMethod_NullContext_IsEmpty() {
        Assert.AreEqual("", WebServerController.getRequestMethod(null));
    }
    //
    [TestMethod]
    public void RequestMethod_HeaderNamedRequestMethod_IsIgnored_Pure() {
        // -- S0 C12: a request header named REQUEST_METHOD must not change the method
        var context = iisShape("GET");
        context.Request.Headers.Add("REQUEST_METHOD", "POST");
        Assert.AreEqual("GET", WebServerController.getRequestMethod(context));
    }
    //
    [TestMethod]
    public void RequestMethod_HeaderNamedRequestMethod_IsIgnored_Core() {
        // -- S0 C12 through the real WebServerController: headers overwrite the same-name server-variable doc property,
        // -- but requestMethod still reads the server variable
        var context = webApiShape("GET");
        context.Request.Headers.Add("REQUEST_METHOD", "POST");
        using (CPClass cp = new(testAppName, context)) {
            Assert.AreEqual("POST", cp.core.docProperties.getText("REQUEST_METHOD"), "precondition: the header overwrote the doc property");
            Assert.AreEqual("GET", cp.core.webServer.requestMethod);
        }
    }
    //
    [TestMethod]
    public void RequestMethod_Core_IisShape() {
        using (CPClass cp = new(testAppName, iisShape("POST"))) {
            Assert.AreEqual("POST", cp.core.webServer.requestMethod);
        }
    }
    //
    [TestMethod]
    public void RequestMethod_Core_NoHttpContext_IsEmpty() {
        using (CPClass cp = new(testAppName)) {
            Assert.AreEqual("", cp.core.webServer.requestMethod);
        }
    }
}
