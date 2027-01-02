using Contensive.BaseClasses;
using Contensive.Processor.Addons.AdminSite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Globalization;

namespace Contensive.Processor.Tests.UnitTests.AdminSite;
//
//====================================================================================================
/// <summary>
/// The sql form of the where-pair values of the admin list. No database is needed.
/// </summary>
[TestClass()]
public class ListViewWherePairTests {
    //
    [TestMethod]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Integer, "5", "5")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Integer, "-5", "-5")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Integer, "", "0")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Integer, null, "0")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Integer, "abc", "0")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Integer, "1,2", "0")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.AutoIdIncrement, "7", "7")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.MemberSelect, "8", "8")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.MemberSelect, "abc", "0")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Lookup, "12", "12")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Lookup, "12 abc", "0")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Float, "1.5", "1.5")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Float, "NaN", "0")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Float, "Infinity", "0")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Float, "1,5", "0")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Currency, "19.95", "19.95")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Currency, "abc", "0")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Text, "O'Neil", " N'O''Neil'")]
    [DataRow(CPContentBaseClass.FieldTypeIdEnum.Boolean, "1", " N'1'")]
    public void GetWherePairSqlValue_MatchesFieldType(CPContentBaseClass.FieldTypeIdEnum fieldTypeId, string value, string expected) {
        CultureInfo culture = CultureInfo.CurrentCulture;
        try {
            foreach (string name in new[] { "en-US", "de-DE" }) {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Assert.AreEqual(expected, ListView.getWherePairSqlValue(fieldTypeId, value), name);
            }
        } finally {
            CultureInfo.CurrentCulture = culture;
        }
    }
}
