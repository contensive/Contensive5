using Contensive.BaseClasses;
using Contensive.Models.Db;
using Contensive.Processor.Controllers;
using Contensive.Processor.Models.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Xml;
using static Contensive.Processor.Tests.TestConstants;

namespace Contensive.Processor.Tests.UnitTests.PageCache;
//
//====================================================================================================
/// <summary>
/// Page cache step 2: Add-ons field pageCacheSafe and Page Content field blockPageCache.
/// Model round-trip, install of a PageCacheSafe node, and export round-trip.
/// Integration tests: need the "test" app with the new aoBase51.xml fields installed.
/// </summary>
[TestClass()]
public class PageCacheFieldsTests {
    //
    // -- read the stored value with a content set, bypassing the model record cache
    private static bool readAddonFlag(CPClass cp, int addonId) {
        using CPCSBaseClass cs = cp.CSNew();
        Assert.IsTrue(cs.OpenRecord("Add-ons", addonId, "", false), "addon record found");
        return cs.GetBoolean("pageCacheSafe");
    }
    //
    private static AddonModel addTestAddon(CPClass cp, bool pageCacheSafe) {
        AddonModel addon = DbBaseModel.addDefault<AddonModel>(cp);
        addon.name = $"PageCacheFieldsTest {cp.Utils.GetRandomInteger()}";
        addon.pageCacheSafe = pageCacheSafe;
        addon.save(cp);
        return addon;
    }
    //
    private static void install(CPClass cp, string addonNodeXml) {
        var doc = new XmlDocument();
        doc.LoadXml(addonNodeXml);
        bool upgradeOk = true;
        var errorMessage = new ErrorReturnModel();
        bool includesDiagnostic = false;
        CollectionInstallAddonController.installNode(cp.core, doc.DocumentElement, "ccguid", 0, ref upgradeOk, ref errorMessage, ref includesDiagnostic);
        Assert.IsTrue(upgradeOk, "installNode reports ok");
    }
    //
    private static string addonNodeXml(string name, string guid, string pageCacheSafeNode) {
        return $"<Addon Name=\"{name}\" Guid=\"{guid}\" Type=\"Add-on\"><Copy>test</Copy>{pageCacheSafeNode}</Addon>";
    }
    //
    //====================================================================================================
    //
    [TestMethod]
    public void PageCacheSafe_Default_IsFalse() {
        using CPClass cp = new(testAppName);
        AddonModel addon = DbBaseModel.addDefault<AddonModel>(cp);
        try {
            Assert.IsFalse(addon.pageCacheSafe);
            Assert.IsFalse(readAddonFlag(cp, addon.id), "new addon defaults to not cache-safe (default-deny)");
        } finally {
            DbBaseModel.delete<AddonModel>(cp, addon.id);
        }
    }
    //
    [TestMethod]
    public void PageCacheSafe_ModelRoundTrip() {
        using CPClass cp = new(testAppName);
        AddonModel addon = addTestAddon(cp, true);
        try {
            Assert.IsTrue(readAddonFlag(cp, addon.id), "saved true");
            Assert.IsTrue(DbBaseModel.create<AddonModel>(cp, addon.id).pageCacheSafe, "model reads true");
            addon.pageCacheSafe = false;
            addon.save(cp);
            Assert.IsFalse(readAddonFlag(cp, addon.id), "saved false");
            Assert.IsFalse(DbBaseModel.create<AddonModel>(cp, addon.id).pageCacheSafe, "model reads false");
        } finally {
            DbBaseModel.delete<AddonModel>(cp, addon.id);
        }
    }
    //
    [TestMethod]
    public void BlockPageCache_ModelRoundTrip() {
        using CPClass cp = new(testAppName);
        PageContentModel page = DbBaseModel.addDefault<PageContentModel>(cp);
        try {
            Assert.IsFalse(page.blockPageCache, "default false");
            page.blockPageCache = true;
            page.save(cp);
            using (CPCSBaseClass cs = cp.CSNew()) {
                Assert.IsTrue(cs.OpenRecord("Page Content", page.id, "", false));
                Assert.IsTrue(cs.GetBoolean("blockPageCache"), "saved true");
            }
            Assert.IsTrue(DbBaseModel.create<PageContentModel>(cp, page.id).blockPageCache, "model reads true");
            page.blockPageCache = false;
            page.save(cp);
            Assert.IsFalse(DbBaseModel.create<PageContentModel>(cp, page.id).blockPageCache, "model reads false");
        } finally {
            DbBaseModel.delete<PageContentModel>(cp, page.id);
        }
    }
    //
    [TestMethod]
    public void PageCacheSafe_InstallNodeTrue_SetsFlag() {
        using CPClass cp = new(testAppName);
        string guid = cp.Utils.CreateGuid();
        string name = $"PageCacheInstallTest {cp.Utils.GetRandomInteger()}";
        try {
            install(cp, addonNodeXml(name, guid, "<PageCacheSafe>true</PageCacheSafe>"));
            AddonModel addon = DbBaseModel.create<AddonModel>(cp, guid);
            Assert.IsNotNull(addon, "addon installed");
            Assert.IsTrue(readAddonFlag(cp, addon.id));
        } finally {
            DbBaseModel.delete<AddonModel>(cp, guid);
        }
    }
    //
    [TestMethod]
    public void PageCacheSafe_InstallNodeYesWithWhitespace_SetsFlag() {
        using CPClass cp = new(testAppName);
        string guid = cp.Utils.CreateGuid();
        string name = $"PageCacheInstallTest {cp.Utils.GetRandomInteger()}";
        try {
            install(cp, addonNodeXml(name, guid, "<PageCacheSafe>\n\t\tYes\n\t</PageCacheSafe>"));
            AddonModel addon = DbBaseModel.create<AddonModel>(cp, guid);
            Assert.IsTrue(readAddonFlag(cp, addon.id));
        } finally {
            DbBaseModel.delete<AddonModel>(cp, guid);
        }
    }
    //
    [TestMethod]
    public void PageCacheSafe_InstallNodeFalse_OverwritesTrue() {
        // -- developer-owned (D3): a node in the collection always overwrites the stored value
        using CPClass cp = new(testAppName);
        AddonModel addon = addTestAddon(cp, true);
        try {
            install(cp, addonNodeXml(addon.name, addon.ccguid, "<PageCacheSafe>false</PageCacheSafe>"));
            Assert.IsFalse(readAddonFlag(cp, addon.id));
        } finally {
            DbBaseModel.delete<AddonModel>(cp, addon.id);
        }
    }
    //
    [TestMethod]
    public void PageCacheSafe_InstallWithoutNode_LeavesValue() {
        // -- S0 Q5: fields with no node are not touched by the installer
        using CPClass cp = new(testAppName);
        AddonModel addon = addTestAddon(cp, true);
        try {
            install(cp, addonNodeXml(addon.name, addon.ccguid, ""));
            Assert.IsTrue(readAddonFlag(cp, addon.id));
        } finally {
            DbBaseModel.delete<AddonModel>(cp, addon.id);
        }
    }
    //
    [TestMethod]
    public void PageCacheSafe_Export_WritesNode() {
        using CPClass cp = new(testAppName);
        AddonModel safeAddon = addTestAddon(cp, true);
        AddonModel unsafeAddon = addTestAddon(cp, false);
        try {
            string includeModules = "";
            string includeStyles = "";
            string safeNode = ExportAddonController.getAddonNode(cp, safeAddon.id, ref includeModules, ref includeStyles);
            string unsafeNode = ExportAddonController.getAddonNode(cp, unsafeAddon.id, ref includeModules, ref includeStyles);
            Assert.IsTrue(safeNode.Contains("<PageCacheSafe>true</PageCacheSafe>"), safeNode);
            Assert.IsTrue(unsafeNode.Contains("<PageCacheSafe>false</PageCacheSafe>"), unsafeNode);
        } finally {
            DbBaseModel.delete<AddonModel>(cp, safeAddon.id);
            DbBaseModel.delete<AddonModel>(cp, unsafeAddon.id);
        }
    }
    //
    [TestMethod]
    public void PageCacheSafe_ExportRoundTrip() {
        // -- export a cache-safe addon, clear the flag, reinstall the exported node: the flag comes back
        using CPClass cp = new(testAppName);
        AddonModel addon = addTestAddon(cp, true);
        try {
            string includeModules = "";
            string includeStyles = "";
            string exported = ExportAddonController.getAddonNode(cp, addon.id, ref includeModules, ref includeStyles);
            //
            addon.pageCacheSafe = false;
            addon.save(cp);
            Assert.IsFalse(readAddonFlag(cp, addon.id), "precondition: cleared");
            //
            install(cp, exported.Trim());
            Assert.IsTrue(readAddonFlag(cp, addon.id), "flag restored from the exported node");
        } finally {
            DbBaseModel.delete<AddonModel>(cp, addon.id);
        }
    }
}
