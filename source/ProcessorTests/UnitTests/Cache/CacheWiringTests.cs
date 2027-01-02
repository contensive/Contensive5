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
/// calls are still there. They do not check that the calls are in the right place.
/// </summary>
[TestClass()]
public class CacheWiringTests {
    //
    private const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    //
    /// <summary>the methods that a method calls</summary>
    private static List<MethodBase> getCalls(MethodBase method) {
        var result = new List<MethodBase>();
        byte[] il = method.GetMethodBody()?.GetILAsByteArray();
        if (il == null) { return result; }
        Type[] typeArguments = method.DeclaringType.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
        Type[] methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (int i = 0; i < il.Length - 4; i++) {
            //
            // -- call and callvirt. Other bytes with the same value almost never form a valid method token
            if ((il[i] != 0x28) && (il[i] != 0x6F)) { continue; }
            try {
                result.Add(method.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1), typeArguments, methodArguments));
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
