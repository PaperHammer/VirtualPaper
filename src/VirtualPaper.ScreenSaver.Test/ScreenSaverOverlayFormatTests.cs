using System.Globalization;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.ScreenSaver.Runtime;

namespace VirtualPaper.ScreenSaver.Test;

[TestClass]
public class ScreenSaverOverlayFormatTests {
    [TestMethod]
    [DataRow(ScreenSaverTimeStyle.Hour24, 0, "00:09")]
    [DataRow(ScreenSaverTimeStyle.Hour24, 15, "15:09")]
    [DataRow(ScreenSaverTimeStyle.Hour12, 0, "12:09 AM")]
    [DataRow(ScreenSaverTimeStyle.Hour12, 12, "12:09 PM")]
    [DataRow(ScreenSaverTimeStyle.Hour12, 15, "3:09 PM")]
    public void TimeStyle_FormatsMidnightNoonAndAfternoon(ScreenSaverTimeStyle style, int hour, string expected) {
        var text = ScreenSaverOverlayText.Create(new() { ShowClock = true, TimeStyle = style },
            new DateTimeOffset(2026, 12, 3, hour, 9, 0, TimeSpan.Zero), CultureInfo.GetCultureInfo("en-US"));
        Assert.AreEqual(expected, text.Clock);
        Assert.AreEqual(string.Empty, text.Date);
    }

    [TestMethod]
    [DataRow("zh-CN", "下午 3:09")]
    [DataRow("ja-JP", "午後 3:09")]
    [DataRow("ko-KR", "오후 3:09")]
    public void Hour12_UsesRegionalDayPeriodBeforeTime(string locale, string expected) {
        var text = ScreenSaverOverlayText.Create(new() { ShowClock = true, TimeStyle = ScreenSaverTimeStyle.Hour12 },
            Now, CultureInfo.GetCultureInfo(locale));
        Assert.AreEqual(expected, text.Clock);
    }

    [TestMethod]
    public void DateStyle_UsesRegionalLongAndShortPatterns_ButIsoAlwaysUsesGregorianYear() {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        culture.DateTimeFormat.LongDatePattern = "'Long' dd MMMM yyyy";
        culture.DateTimeFormat.ShortDatePattern = "dd.MM.yyyy";
        var options = new ScreenSaverOverlayOptions { ShowDate = true };
        Assert.AreEqual("Long 03 December 2026", ScreenSaverOverlayText.Create(options, Now, culture).Date);
        Assert.AreEqual("03.12.2026", ScreenSaverOverlayText.Create(options with { DateStyle = ScreenSaverDateStyle.Short }, Now, culture).Date);
        var islamic = CultureInfo.GetCultureInfo("ar-SA");
        Assert.AreEqual("2026-12-03", ScreenSaverOverlayText.Create(options with { DateStyle = ScreenSaverDateStyle.Iso }, Now, islamic).Date);
    }

    [TestMethod]
    public void HiddenFields_StayEmptyWithCustomFormats_AndInvalidFormatsFallBack() {
        var culture = CultureInfo.GetCultureInfo("en-US");
        var options = new ScreenSaverOverlayOptions { TimeStyle = ScreenSaverTimeStyle.Hour12, DateStyle = ScreenSaverDateStyle.Iso };
        Assert.AreEqual(string.Empty, ScreenSaverOverlayText.Create(options, Now, culture).Clock);
        Assert.AreEqual(string.Empty, ScreenSaverOverlayText.Create(options, Now, culture).Date);
        var text = ScreenSaverOverlayText.Create(options with {
            ShowClock = true, ShowDate = true, TimeStyle = (ScreenSaverTimeStyle)999, DateStyle = (ScreenSaverDateStyle)999 }, Now, culture);
        Assert.AreEqual("3:09 PM", text.Clock);
        Assert.AreEqual("Thursday, December 3, 2026", text.Date);
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 3, 15, 9, 0, TimeSpan.Zero);
}
