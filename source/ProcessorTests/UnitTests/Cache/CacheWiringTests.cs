using Contensive.CLI;
using Contensive.Processor.Addons.Housekeeping;
using Contensive.Processor.Controllers;
using Contensive.Processor.Controllers.Build;
using Contensive.Processor.Models.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Contensive.Processor.Tests.UnitTests.Cache;
//
//====================================================================================================
/// <summary>
/// Job 20270101-contensive5-cache-after-install. An install cannot run without a database, so these tests read the compiled methods and check that the
/// calls are still there. They do not check that the calls are in the right place. The cc commands are linked source, cc itself is not referenced.
/// </summary>
[TestClass()]
public class CacheWiringTests {
    //
    private const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    //
    /// <summary>the methods that a method calls</summary>
    private static List<MethodBase> getCalls(MethodBase method) => getCallsWithOffset(method).Select(x => x.target).ToList();
    //
    /// <summary>the methods that a method calls, and where in the compiled code</summary>
    private static List<(MethodBase target, int offset)> getCallsWithOffset(MethodBase method) {
        var result = new List<(MethodBase target, int offset)>();
        byte[] il = method.GetMethodBody()?.GetILAsByteArray();
        if (il == null) { return result; }
        Type[] typeArguments = method.DeclaringType.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
        Type[] methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (int i = 0; i < il.Length - 4; i++) {
            //
            // -- call and callvirt. Other bytes with the same value almost never form a valid method token
            if ((il[i] != 0x28) && (il[i] != 0x6F)) { continue; }
            try {
                result.Add((method.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1), typeArguments, methodArguments), i));
            } catch (Exception) {
                // -- not a method token
            }
        }
        return result;
    }
    //
    private static bool calls(MethodBase method, Type type, string name) => getCalls(method).Any(x => (x.DeclaringType == type) && (x.Name == name));
    //
    [TestMethod]
    [DataRow(typeof(CollectionInstallController), "installBaseCollection")]
    [DataRow(typeof(CollectionInstallController), "installCollectionFromCollectionFolder")]
    [DataRow(typeof(CollectionInstallController), "installCollectionsFromTempFolder")]
    [DataRow(typeof(CollectionInstallController), "installCollectionFromTempFile")]
    [DataRow(typeof(CollectionLibraryController), "installCollectionFromLibrary")]
    [DataRow(typeof(CollectionUninstallController), "uninstallCollection")]
    [DataRow(typeof(BuildController), "upgrade")]
    public void install_usesTheInstallScope(Type type, string name) {
        List<MethodInfo> methods = type.GetMethods(all).Where(x => x.Name == name).ToList();
        Assert.IsTrue(methods.Count > 0, $"{name} not found, update this test");
        Assert.IsTrue(methods.Any(x => calls(x, typeof(CacheController), "beginInstall")), $"without beginInstall, {name} restarts the website at every clear");
    }
    //
    [TestMethod]
    [DataRow(typeof(InstallCmd), "execute", 2)] // one app, all apps
    [DataRow(typeof(InstallFileCmd), "installCollectionFile", 1)]
    [DataRow(typeof(UpgradeCmd), "execute", 2)]
    public void ccInstallCommand_usesTheInstallScope(Type type, string name, int expected) {
        MethodInfo method = type.GetMethod(name, all);
        Assert.AreEqual(expected, getCalls(method).Count(x => (x.DeclaringType == typeof(CacheController)) && (x.Name == "beginInstall")));
    }
    //
    private static bool isSharedClear(MethodBase method) => new[] { "invalidateAll", "clearAll" }.Contains(method.Name, StringComparer.OrdinalIgnoreCase);
    //
    [TestMethod]
    public void ccHousekeep_clearsOnlyItsOwnProcess() {
        List<MethodBase> found = getCalls(typeof(HousekeepCmd).GetMethod("execute", all));
        Assert.AreEqual(2, found.Count(x => x.Name == "invalidateAllInThisProcess"), "one app, all apps");
        Assert.IsFalse(found.Any(isSharedClear), "housekeeping must not restart the website");
    }
    //
    [TestMethod]
    public void housekeeping_tellsTheWebsiteOnce_andOnlyIfAColumnChanged() {
        int dropIndexCalls = 0;
        foreach (MethodInfo method in typeof(ContentFieldClass).GetMethods(all)) {
            byte[] il = method.GetMethodBody()?.GetILAsByteArray();
            foreach ((MethodBase target, int offset) in getCallsWithOffset(method)) {
                Assert.IsFalse(isSharedClear(target), $"{method.Name} restarts the website");
                Assert.IsFalse((target.Name == "tellOtherProcesses") && (method.Name != "executeDailyTasks"), $"{method.Name} restarts the website for every column");
                if (target.Name != "dropIndexesReferencingColumn") { continue; }
                //
                // -- the last argument is false (ldc.i4.0)
                dropIndexCalls++;
                Assert.IsTrue((target.GetParameters().Length == 3) && (il[offset - 1] == 0x16), $"{method.Name} restarts the website for every column");
            }
        }
        Assert.AreEqual(2, dropIndexCalls);
        //
        // -- one call, in the finally block, after a condition (brfalse)
        MethodInfo daily = typeof(ContentFieldClass).GetMethod("executeDailyTasks", all);
        int tellOffset = getCallsWithOffset(daily).Single(x => x.target.Name == "tellOtherProcesses").offset;
        ExceptionHandlingClause block = daily.GetMethodBody().ExceptionHandlingClauses.Single(x => (x.Flags == ExceptionHandlingClauseOptions.Finally)
            && (x.HandlerOffset <= tellOffset) && (tellOffset < x.HandlerOffset + x.HandlerLength));
        byte[] before = daily.GetMethodBody().GetILAsByteArray().Skip(block.HandlerOffset).Take(tellOffset - block.HandlerOffset).ToArray();
        Assert.IsTrue(before.Contains((byte)0x2C) || before.Contains((byte)0x39), "the website restarts at every housekeeping");
    }
    //
    // -- an addon that was compiled against the old version calls exactly these
    [TestMethod]
    public void oldPublicSignatures_stillExist() {
        Assert.IsNotNull(typeof(DbController).GetMethod("dropIndexesReferencingColumn", new[] { typeof(string), typeof(string) }));
        Assert.IsNotNull(typeof(ContentMetadataModel).GetMethod("setCache", new[] { typeof(CoreController), typeof(int), typeof(ContentMetadataModel) }));
    }
    //
    [TestMethod]
    public void taskRunner_checksAnEndedProcess() {
        MethodInfo method = typeof(TaskRunnerController).GetMethod("runTasks_app", all);
        Assert.IsTrue(calls(method, typeof(CacheController), "finishInstallOfEndedProcess"));
    }
    //
    [TestMethod]
    [DataRow(typeof(CacheRuntimeController))]
    [DataRow(typeof(RouteMapModel))]
    [DataRow(typeof(ContentMetadataModel))]
    public void list_isStoredWithASaveDate(Type type) {
        int found = 0;
        foreach (MethodInfo method in type.GetMethods(all)) {
            foreach (MethodBase store in getCalls(method).Where(x => (x.DeclaringType == typeof(CacheController)) && (x.Name == "storeObject"))) {
                found++;
                Assert.AreEqual("saveDate", store.GetParameters().Last().Name, $"{type.Name}.{method.Name} stores a list with the date of the store, not of the read");
            }
        }
        Assert.IsTrue(found > 0);
    }
}
