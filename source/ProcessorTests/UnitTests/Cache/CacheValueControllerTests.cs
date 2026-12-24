using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using System;

namespace Contensive.Processor.Tests.UnitTests.Cache;
//
//====================================================================================================
/// <summary>
/// Job 20261103-aoEcommerce-donation-form, finding F1. cache.getInteger() returned 0 for every integer read from Redis.
/// No site, cache or database required.
/// </summary>
[TestClass()]
public class CacheValueControllerTests {
    //
    private class DocClass {
        public object content { get; set; }
    }
    //
    /// <summary>the value as it comes back from a json cache document</summary>
    private static object roundTrip(object content) {
        return JsonConvert.DeserializeObject<DocClass>(JsonConvert.SerializeObject(new DocClass { content = content })).content;
    }
    //
    [TestMethod]
    public void cacheValue_intSurvivesJson() {
        object content = roundTrip(7);
        Assert.IsInstanceOfType(content, typeof(long));
        Assert.IsTrue(CacheValueController.tryConvert(content, out int value));
        Assert.AreEqual(7, value);
        Assert.IsTrue(CacheValueController.tryConvert(content, out int? nullableValue));
        Assert.AreEqual(7, nullableValue);
    }
    //
    [TestMethod]
    public void cacheValue_otherNumbersSurviveJson() {
        Assert.IsTrue(CacheValueController.tryConvert(roundTrip(1.25m), out decimal money));
        Assert.AreEqual(1.25m, money);
        Assert.IsTrue(CacheValueController.tryConvert(roundTrip(3), out double number));
        Assert.AreEqual(3d, number);
    }
    //
    [TestMethod]
    public void cacheValue_sameTypeUnchanged() {
        var date = new DateTime(2026, 12, 24, 1, 2, 3);
        Assert.IsTrue(CacheValueController.tryConvert("a", out string text));
        Assert.AreEqual("a", text);
        Assert.IsTrue(CacheValueController.tryConvert(date, out DateTime dateBack));
        Assert.AreEqual(date, dateBack);
        Assert.IsTrue(CacheValueController.tryConvert(true, out bool flag));
        Assert.IsTrue(flag);
    }
    //
    [TestMethod]
    public void cacheValue_enumAndNumber() {
        Assert.IsTrue(CacheValueController.tryConvert(roundTrip(DayOfWeek.Friday), out DayOfWeek fromJson));
        Assert.AreEqual(DayOfWeek.Friday, fromJson);
        Assert.IsTrue(CacheValueController.tryConvert(5, out DayOfWeek fromInt));
        Assert.AreEqual(DayOfWeek.Friday, fromInt);
        Assert.IsTrue(CacheValueController.tryConvert(DayOfWeek.Friday, out int fromEnum));
        Assert.AreEqual(5, fromEnum);
    }
    //
    [TestMethod]
    public void cacheValue_mismatchIsMiss() {
        Assert.IsFalse(CacheValueController.tryConvert("7", out int _));
        Assert.IsFalse(CacheValueController.tryConvert(7L, out string _));
        Assert.IsFalse(CacheValueController.tryConvert(true, out int _));
        Assert.IsFalse(CacheValueController.tryConvert(1.5d, out int _));
        Assert.IsFalse(CacheValueController.tryConvert(long.MaxValue, out int _));
        Assert.IsFalse(CacheValueController.tryConvert(null, out int _));
    }
}
