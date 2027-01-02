using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Contensive.Processor.Tests.UnitTests.Db;
//
//====================================================================================================
/// <summary>
/// The text form of an sql value. No database is needed.
/// </summary>
[TestClass()]
public class EncodeSqlTextTests {
    //
    [TestMethod]
    [DataRow(null, "null")]
    [DataRow("", "null")]
    [DataRow("abc", " N'abc'")]
    [DataRow(" a b ", " N' a b '")]
    [DataRow("O'Neil", " N'O''Neil'")]
    [DataRow("'", " N''''")]
    [DataRow("''", " N''''''")]
    public void EncodeSqlText_KnownValues(string text, string expected) {
        Assert.AreEqual(expected, DbController.encodeSQLText(text));
    }
    //
    [TestMethod]
    [DataRow("abc", " N'%abc%'")]
    [DataRow("O'Neil", " N'%O''Neil%'")]
    [DataRow("50%_[x", " N'%50[%][_][[]x%'")]
    public void EncodeSqlTextLike_KnownValues(string text, string expected) {
        Assert.AreEqual(expected, DbController.encodeSqlTextLike(text));
    }
}
