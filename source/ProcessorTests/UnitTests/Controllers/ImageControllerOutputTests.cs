using Contensive.Processor.Controllers;
using Contensive.Processor.Models.Domain;
using Contensive.Processor.Tests.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using System;
using System.IO;
using static Contensive.Processor.Tests.TestConstants;

namespace Contensive.Processor.Tests.UnitTests.Controllers;

//
//====================================================================================================
/// <summary>
/// Characterization tests for ImageController: they record what the resize code writes today
/// (file, pixel size, format, alpha, frames, alt-size record), so a change of image library can be
/// checked against them. File properties are read from headers by ImageFileInfo, not by an image library.
/// Each test copies its fixtures from TestData\Images into its own CDN folder and deletes that folder.
/// </summary>
[TestClass()]
public class ImageControllerOutputTests {
    //
    private static string fixtureLocalPath(string fixtureName) => Path.Combine(AppContext.BaseDirectory, "TestData", "Images", fixtureName);
    //
    //====================================================================================================
    /// <summary>
    /// A CDN folder unique to one test, so file-exists and cache lookups never see another test's output.
    /// </summary>
    private static string newTestFolder() => $"imageControllerTests/{Guid.NewGuid():N}/";
    //
    //====================================================================================================
    /// <summary>
    /// Copy a fixture into the test's CDN folder and return its CDN path.
    /// </summary>
    private static string addFixture(CPClass cp, string folder, string fixtureName) {
        string cdnPathFilename = $"{folder}{fixtureName}";
        cp.CdnFiles.SaveBinary(cdnPathFilename, System.IO.File.ReadAllBytes(fixtureLocalPath(fixtureName)));
        Assert.IsTrue(cp.CdnFiles.FileExists(cdnPathFilename), $"fixture not saved to CDN [{cdnPathFilename}]");
        return cdnPathFilename;
    }
    //
    //====================================================================================================
    /// <summary>
    /// Call the public resize method that matches saveAsWebP and cropOrPad.
    /// </summary>
    private static string resize(CPClass cp, string src, int width, int height, bool saveAsWebP, bool cropOrPad, ref string imageAltSizes, out bool isNewSize) {
        if (cropOrPad) {
            return saveAsWebP
                ? ImageController.resizeAndCrop(cp.core, src, width, height, ref imageAltSizes, out isNewSize)
                : ImageController.resizeAndCropNoTypeChange(cp.core, src, width, height, ref imageAltSizes, out isNewSize);
        }
        return saveAsWebP
            ? ImageController.resizeAndPad(cp.core, src, width, height, ref imageAltSizes, out isNewSize)
            : ImageController.resizeAndPadNoTypeChange(cp.core, src, width, height, ref imageAltSizes, out isNewSize);
    }
    //
    private static ImageFileInfo readOutput(CPClass cp, string cdnPathFilename) {
        Assert.IsTrue(cp.CdnFiles.FileExists(cdnPathFilename), $"output file not found [{cdnPathFilename}]");
        return ImageFileInfo.read(cp.CdnFiles.ReadBinary(cdnPathFilename));
    }
    //
    private static ImageAltSizeEntry findEntry(string imageAltSizes, int width, int height, bool cropOrPad) {
        var model = JsonConvert.DeserializeObject<ImageAltSizeListModel>(imageAltSizes);
        Assert.IsNotNull(model, $"imageAltSizes is not JSON [{imageAltSizes}]");
        var entry = model.sizes.Find(e => e.w == width && e.h == height && e.crop == cropOrPad);
        Assert.IsNotNull(entry, $"no alt size entry for {width}x{height} crop={cropOrPad} in [{imageAltSizes}]");
        return entry;
    }
    //
    //====================================================================================================
    /// <summary>
    /// The file written for each resize case: returned path, format and pixel size. Padded output must keep an alpha channel.
    /// Alpha is not checked for crop: today a crop to PNG has alpha only after a pad has run in the same process.
    /// </summary>
    [TestMethod]
    // -- landscape 1920x600, square hole, shrink
    [DataRow("CarouselSample.png", 300, 300, false, true, "CarouselSample-300x300.png", "png", 300, 300)]
    [DataRow("CarouselSample.png", 300, 300, false, false, "CarouselSample-pad-300x300.png", "png", 300, 300)]
    [DataRow("CarouselSample.png", 300, 300, true, true, "CarouselSample-300x300.webp", "webp", 300, 300)]
    [DataRow("CarouselSample.png", 300, 300, true, false, "CarouselSample-pad-300x300.webp", "webp", 300, 300)]
    // -- landscape, square hole larger than the image: never upscaled, cropped or padded to the hole's proportions
    [DataRow("CarouselSample.png", 3000, 3000, false, true, "CarouselSample-3000x3000.png", "png", 600, 600)]
    [DataRow("CarouselSample.png", 3000, 3000, false, false, "CarouselSample-pad-3000x3000.png", "png", 1920, 1920)]
    [DataRow("CarouselSample.png", 3000, 3000, true, true, "CarouselSample-3000x3000.webp", "webp", 600, 600)]
    [DataRow("CarouselSample.png", 3000, 3000, true, false, "CarouselSample-pad-3000x3000.webp", "webp", 1920, 1920)]
    // -- portrait 414x558 with alpha
    [DataRow("SampleTextAndImage.png", 300, 300, false, true, "SampleTextAndImage-300x300.png", "png", 300, 300)]
    [DataRow("SampleTextAndImage.png", 300, 300, false, false, "SampleTextAndImage-pad-300x300.png", "png", 300, 300)]
    [DataRow("SampleTextAndImage.png", 300, 300, true, true, "SampleTextAndImage-300x300.webp", "webp", 300, 300)]
    [DataRow("SampleTextAndImage.png", 300, 300, true, false, "SampleTextAndImage-pad-300x300.webp", "webp", 300, 300)]
    [DataRow("SampleTextAndImage.png", 3000, 3000, false, true, "SampleTextAndImage-3000x3000.png", "png", 414, 414)]
    [DataRow("SampleTextAndImage.png", 3000, 3000, false, false, "SampleTextAndImage-pad-3000x3000.png", "png", 558, 558)]
    [DataRow("SampleTextAndImage.png", 3000, 3000, true, true, "SampleTextAndImage-3000x3000.webp", "webp", 414, 414)]
    [DataRow("SampleTextAndImage.png", 3000, 3000, true, false, "SampleTextAndImage-pad-3000x3000.webp", "webp", 558, 558)]
    // -- non-square hole
    [DataRow("CarouselSample.png", 400, 300, false, true, "CarouselSample-400x300.png", "png", 400, 300)]
    [DataRow("CarouselSample.png", 400, 300, false, false, "CarouselSample-pad-400x300.png", "png", 400, 300)]
    [DataRow("CarouselSample.png", 50, 50, false, true, "CarouselSample-50x50.png", "png", 50, 50)]
    // -- one dimension 0: proportional, never upscaled
    [DataRow("CarouselSample.png", 480, 0, false, true, "CarouselSample-480x0.png", "png", 480, 150)]
    [DataRow("CarouselSample.png", 0, 100, false, true, "CarouselSample-0x100.png", "png", 320, 100)]
    [DataRow("CarouselSample.png", 3000, 0, false, true, "CarouselSample-3000x0.png", "png", 1920, 600)]
    // -- transparent PNG
    [DataRow("alpha.png", 100, 100, false, true, "alpha-100x100.png", "png", 100, 100)]
    [DataRow("alpha.png", 100, 100, false, false, "alpha-pad-100x100.png", "png", 100, 100)]
    [DataRow("alpha.png", 100, 100, true, false, "alpha-pad-100x100.webp", "webp", 100, 100)]
    // -- other source formats. GIF and BMP cannot be written, so their resized copies are PNG
    [DataRow("photo.jpg", 100, 100, false, true, "photo-100x100.jpg", "jpeg", 100, 100)]
    [DataRow("photo.jpg", 100, 100, false, false, "photo-pad-100x100.jpg", "jpeg", 100, 100)]
    [DataRow("photo.jpg", 100, 100, true, true, "photo-100x100.webp", "webp", 100, 100)]
    [DataRow("tall.gif", 100, 100, false, true, "tall-100x100.png", "png", 100, 100)]
    [DataRow("tall.gif", 100, 100, true, true, "tall-100x100.webp", "webp", 100, 100)]
    [DataRow("sample.bmp", 100, 100, false, true, "sample-100x100.png", "png", 100, 100)]
    [DataRow("sample.bmp", 100, 100, true, true, "sample-100x100.webp", "webp", 100, 100)]
    [DataRow("sample.webp", 100, 100, false, true, "sample-100x100.webp", "webp", 100, 100)]
    public void resize_writesExpectedFile(string fixture, int width, int height, bool saveAsWebP, bool cropOrPad, string expectedFilename, string expectedFormat, int expectedWidth, int expectedHeight) {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, fixture);
            string imageAltSizes = "";
            //
            string result = resize(cp, src, width, height, saveAsWebP, cropOrPad, ref imageAltSizes, out bool isNewSize);
            //
            Assert.AreEqual($"{folder}{expectedFilename}", result);
            Assert.IsTrue(isNewSize);
            var info = readOutput(cp, result);
            Assert.AreEqual(expectedFormat, info.format, $"format of {result}: {info}");
            Assert.AreEqual(expectedWidth, info.width, $"width of {result}: {info}");
            Assert.AreEqual(expectedHeight, info.height, $"height of {result}: {info}");
            if (!cropOrPad && expectedFormat != "jpeg") {
                Assert.IsTrue(info.hasAlpha, $"padded output must have an alpha channel: {info}");
            }
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// An animated GIF is resized from its first frame and saved as a single-frame PNG.
    /// </summary>
    [TestMethod]
    public void resize_animatedGif_savedAsPngFromFirstFrame() {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, "animated.gif");
            Assert.AreEqual(3, ImageFileInfo.read(System.IO.File.ReadAllBytes(fixtureLocalPath("animated.gif"))).frameCount);
            string imageAltSizes = "";
            //
            string result = ImageController.resizeAndCropNoTypeChange(cp.core, src, 60, 60, ref imageAltSizes, out bool _);
            //
            Assert.AreEqual($"{folder}animated-60x60.png", result);
            var info = readOutput(cp, result);
            Assert.AreEqual("png", info.format);
            Assert.AreEqual(60, info.width);
            Assert.AreEqual(60, info.height);
            Assert.AreEqual(1, info.frameCount);
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// The aw/ah values stored in imageAltSizes for a newly created size are the size of the file written.
    /// </summary>
    [TestMethod]
    [DataRow(300, 300, true, 300, 300)]
    [DataRow(300, 300, false, 300, 300)]
    [DataRow(3000, 3000, true, 600, 600)]
    [DataRow(3000, 3000, false, 1920, 1920)]
    [DataRow(480, 0, true, 480, 150)]
    [DataRow(0, 100, true, 320, 100)]
    [DataRow(3000, 0, true, 1920, 600)]
    public void resize_newSize_recordsOutputFileDimensions(int width, int height, bool cropOrPad, int expectedAw, int expectedAh) {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, "CarouselSample.png");
            string imageAltSizes = "";
            //
            string result = resize(cp, src, width, height, false, cropOrPad, ref imageAltSizes, out bool _);
            //
            Assert.AreEqual(ImageAltSizeListModel.currentVersion, JsonConvert.DeserializeObject<ImageAltSizeListModel>(imageAltSizes).version);
            var entry = findEntry(imageAltSizes, width, height, cropOrPad);
            Assert.AreEqual(expectedAw, entry.aw, "aw");
            Assert.AreEqual(expectedAh, entry.ah, "ah");
            var info = readOutput(cp, result);
            Assert.AreEqual(info.width, entry.aw, $"aw must match the file: {info}");
            Assert.AreEqual(info.height, entry.ah, $"ah must match the file: {info}");
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Second and later calls for a size that already exists: from the alt size list, from cache, and from the file on disk.
    /// The cache and file paths read the real file size.
    /// </summary>
    [TestMethod]
    public void resize_existingSize_listCacheAndFilePaths() {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, "CarouselSample.png");
            string expected = $"{folder}CarouselSample-300x300.png";
            //
            // -- first call creates the file
            string imageAltSizes = "";
            Assert.AreEqual(expected, ImageController.resizeAndCropNoTypeChange(cp.core, src, 300, 300, ref imageAltSizes, out bool isNewSize1));
            Assert.IsTrue(isNewSize1);
            //
            // -- size in the alt size list: same path, not new, list unchanged
            string listBefore = imageAltSizes;
            Assert.AreEqual(expected, ImageController.resizeAndCropNoTypeChange(cp.core, src, 300, 300, ref imageAltSizes, out bool isNewSize2));
            Assert.IsFalse(isNewSize2);
            Assert.AreEqual(listBefore, imageAltSizes);
            //
            // -- empty list, size cached as existing: new entry with the real file size
            string fromCache = "";
            Assert.AreEqual(expected, ImageController.resizeAndCropNoTypeChange(cp.core, src, 300, 300, ref fromCache, out bool isNewSize3));
            Assert.IsTrue(isNewSize3);
            var cacheEntry = findEntry(fromCache, 300, 300, true);
            Assert.AreEqual(300, cacheEntry.aw);
            Assert.AreEqual(300, cacheEntry.ah);
            //
            // -- empty list, cache cleared, file exists: new entry with the real file size
            cp.Cache.InvalidateAll();
            string fromFile = "";
            Assert.AreEqual(expected, ImageController.resizeAndCropNoTypeChange(cp.core, src, 300, 300, ref fromFile, out bool isNewSize4));
            Assert.IsTrue(isNewSize4);
            var fileEntry = findEntry(fromFile, 300, 300, true);
            Assert.AreEqual(300, fileEntry.aw);
            Assert.AreEqual(300, fileEntry.ah);
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// A legacy comma-delimited alt size list is converted to JSON, its size is read from the file,
    /// and isNewSize is true so the caller saves the converted list.
    /// </summary>
    [TestMethod]
    public void resize_legacyAltSizeList_convertedAndHeightReadFromFile() {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, "CarouselSample.png");
            string created = "";
            ImageController.resizeAndCropNoTypeChange(cp.core, src, 480, 0, ref created, out bool _);
            //
            string imageAltSizes = $"{src},480x0.png";
            string result = ImageController.resizeAndCropNoTypeChange(cp.core, src, 480, 0, ref imageAltSizes, out bool isNewSize);
            //
            Assert.AreEqual($"{folder}CarouselSample-480x0.png", result);
            Assert.IsTrue(isNewSize);
            Assert.IsTrue(imageAltSizes.TrimStart().StartsWith("{"), $"expected JSON [{imageAltSizes}]");
            var entry = findEntry(imageAltSizes, 480, 0, true);
            Assert.AreEqual(480, entry.aw);
            Assert.AreEqual(150, entry.ah);
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// A version 2 list (saved before the size fix) with wrong aw/ah: the size is read from the file,
    /// the list is saved as version 3 with isNewSize true, and the next call with that list changes nothing.
    /// </summary>
    [TestMethod]
    public void resize_version2List_sizeCorrectedFromFile() {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, "CarouselSample.png");
            string created = "";
            ImageController.resizeAndCropNoTypeChange(cp.core, src, 300, 300, ref created, out bool _);
            //
            // -- the list as the old code saved it: version 2, aw/ah = source size
            var oldModel = JsonConvert.DeserializeObject<ImageAltSizeListModel>(created);
            oldModel.version = 2;
            oldModel.sizes[0].aw = 1920;
            oldModel.sizes[0].ah = 600;
            string imageAltSizes = JsonConvert.SerializeObject(oldModel);
            //
            string result = ImageController.resizeAndCropNoTypeChange(cp.core, src, 300, 300, ref imageAltSizes, out bool isNewSize);
            //
            Assert.AreEqual($"{folder}CarouselSample-300x300.png", result);
            Assert.IsTrue(isNewSize);
            var corrected = JsonConvert.DeserializeObject<ImageAltSizeListModel>(imageAltSizes);
            Assert.AreEqual(ImageAltSizeListModel.currentVersion, corrected.version);
            var entry = findEntry(imageAltSizes, 300, 300, true);
            Assert.AreEqual(300, entry.aw);
            Assert.AreEqual(300, entry.ah);
            //
            // -- second call with the corrected list: nothing to save
            string savedList = imageAltSizes;
            ImageController.resizeAndCropNoTypeChange(cp.core, src, 300, 300, ref imageAltSizes, out bool isNewSize2);
            Assert.IsFalse(isNewSize2);
            Assert.AreEqual(savedList, imageAltSizes);
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// cp.Image.ResizeAndCropWithDimensions: path and the width/height of the file written.
    /// </summary>
    [TestMethod]
    public void resizeAndCropWithDimensions_reportsOutputFileDimensions() {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, "CarouselSample.png");
            string imageAltSizes = "";
            //
            var result = ImageController.resizeAndCropWithDimensions(cp.core, src, 300, 300, ref imageAltSizes);
            //
            Assert.AreEqual($"{folder}CarouselSample-300x300.webp", result.path);
            Assert.IsTrue(result.isNewSize);
            var info = readOutput(cp, result.path);
            Assert.AreEqual(300, info.width);
            Assert.AreEqual(300, info.height);
            Assert.AreEqual(300, result.width);
            Assert.AreEqual(300, result.height);
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// cp.Image.GetImgSrcSet with width only: breakpoints 400, 500 and 1000, WebP, proportional height.
    /// </summary>
    [TestMethod]
    public void getImgSrcSet_widthOnly() {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, "CarouselSample.png");
            string imageAltSizes = "";
            //
            var result = ImageController.getImgSrcSet(cp.core, src, 1000, 0, ref imageAltSizes);
            //
            StringAssert.Contains(result.srcset, $"{folder}CarouselSample-400x0.webp 400w");
            StringAssert.Contains(result.srcset, $"{folder}CarouselSample-500x0.webp 500w");
            StringAssert.Contains(result.srcset, $"{folder}CarouselSample-1000x0.webp 1000w");
            Assert.AreEqual(3, result.srcset.Split(',').Length, result.srcset);
            StringAssert.EndsWith(result.src, $"{folder}CarouselSample-1000x0.webp");
            Assert.AreEqual("(max-width: 1000px) 100vw, 1000px", result.sizes);
            Assert.AreEqual(1000, result.imageWidth);
            Assert.AreEqual(312, result.imageHeight);
            var info = readOutput(cp, $"{folder}CarouselSample-500x0.webp");
            Assert.AreEqual("webp", info.format);
            Assert.AreEqual(500, info.width);
            Assert.AreEqual(156, info.height);
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// cp.Image.GetImgSrcSet with width and height: breakpoints 400 and 800, cropped to 2:1.
    /// imageWidth/imageHeight are the size of the largest file written.
    /// </summary>
    [TestMethod]
    public void getImgSrcSet_widthAndHeight() {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, "CarouselSample.png");
            string imageAltSizes = "";
            //
            var result = ImageController.getImgSrcSet(cp.core, src, 800, 400, ref imageAltSizes);
            //
            StringAssert.Contains(result.srcset, $"{folder}CarouselSample-400x200.webp 400w");
            StringAssert.Contains(result.srcset, $"{folder}CarouselSample-800x400.webp 800w");
            Assert.AreEqual(2, result.srcset.Split(',').Length, result.srcset);
            var info = readOutput(cp, $"{folder}CarouselSample-800x400.webp");
            Assert.AreEqual(800, info.width);
            Assert.AreEqual(400, info.height);
            Assert.AreEqual(800, result.imageWidth);
            Assert.AreEqual(400, result.imageHeight);
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// A file that cannot be read as an image returns a gray PNG placeholder at the hole size (200 when a dimension is 0).
    /// </summary>
    [TestMethod]
    [DataRow("truncated.png", 100, 100, "truncated-placeholder-100x100.png", 100, 100)]
    [DataRow("notAnImage.png", 100, 100, "notAnImage-placeholder-100x100.png", 100, 100)]
    [DataRow("notAnImage.png", 0, 100, "notAnImage-placeholder-200x100.png", 200, 100)]
    public void resize_unreadableImage_returnsPlaceholder(string fixture, int width, int height, string expectedFilename, int expectedWidth, int expectedHeight) {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, fixture);
            string imageAltSizes = "";
            //
            string result = ImageController.resizeAndCropNoTypeChange(cp.core, src, width, height, ref imageAltSizes, out bool isNewSize);
            //
            Assert.AreEqual($"{folder}{expectedFilename}", result);
            Assert.IsFalse(isNewSize);
            var info = readOutput(cp, result);
            Assert.AreEqual("png", info.format);
            Assert.AreEqual(expectedWidth, info.width);
            Assert.AreEqual(expectedHeight, info.height);
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Types that cannot be read (TGA and its variants, PBM) are returned unresized, with or without WebP output.
    /// The file does not need to exist: the type is checked before the file is read.
    /// </summary>
    [TestMethod]
    [DataRow(".tga", false)]
    [DataRow(".tga", true)]
    [DataRow(".vda", false)]
    [DataRow(".icb", false)]
    [DataRow(".vst", false)]
    [DataRow(".pbm", false)]
    [DataRow(".pbm", true)]
    public void resize_unreadableType_returnsOriginal(string fileExt, bool saveAsWebP) {
        using CPClass cp = new(testAppName);
        string src = $"{newTestFolder()}image{fileExt}";
        string imageAltSizes = "";
        //
        string result = resize(cp, src, 100, 100, saveAsWebP, true, ref imageAltSizes, out bool isNewSize);
        //
        Assert.AreEqual(src, result);
        Assert.IsFalse(isNewSize);
        Assert.AreEqual("", imageAltSizes);
    }
    //
    //====================================================================================================
    /// <summary>
    /// A GIF size listed from before the switch to PNG output (entry file "100x100.gif") is not reused:
    /// the PNG is created and added to the list.
    /// </summary>
    [TestMethod]
    public void resize_gifListedAsGif_createsPng() {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, "tall.gif");
            var oldModel = new ImageAltSizeListModel { src = src };
            oldModel.sizes.Add(new ImageAltSizeEntry { w = 100, h = 100, aw = 100, ah = 100, f = "100x100.gif", crop = true });
            string imageAltSizes = JsonConvert.SerializeObject(oldModel);
            //
            string result = ImageController.resizeAndCropNoTypeChange(cp.core, src, 100, 100, ref imageAltSizes, out bool isNewSize);
            //
            Assert.AreEqual($"{folder}tall-100x100.png", result);
            Assert.IsTrue(isNewSize);
            var info = readOutput(cp, result);
            Assert.AreEqual("png", info.format);
            var model = JsonConvert.DeserializeObject<ImageAltSizeListModel>(imageAltSizes);
            Assert.IsNotNull(model.sizes.Find(e => e.f == "100x100.png"), imageAltSizes);
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Arguments that return without resizing: missing source, negative size, 0x0, empty filename.
    /// </summary>
    [TestMethod]
    public void resize_noResizeArguments_returnOriginal() {
        using CPClass cp = new(testAppName);
        string folder = newTestFolder();
        try {
            string src = addFixture(cp, folder, "CarouselSample.png");
            string missing = $"{folder}missing.png";
            string imageAltSizes = "";
            //
            Assert.AreEqual(missing, ImageController.resizeAndCropNoTypeChange(cp.core, missing, 100, 100, ref imageAltSizes, out bool isNewMissing));
            Assert.IsFalse(isNewMissing);
            Assert.AreEqual(src, ImageController.resizeAndCropNoTypeChange(cp.core, src, -1, 100, ref imageAltSizes, out bool isNewNegative));
            Assert.IsFalse(isNewNegative);
            Assert.AreEqual(src, ImageController.resizeAndCropNoTypeChange(cp.core, src, 0, 0, ref imageAltSizes, out bool isNewZero));
            Assert.IsFalse(isNewZero);
            Assert.AreEqual("", ImageController.resizeAndCropNoTypeChange(cp.core, "", 100, 100, ref imageAltSizes, out bool isNewEmpty));
            Assert.IsFalse(isNewEmpty);
            Assert.AreEqual("", imageAltSizes);
        } finally {
            cp.CdnFiles.DeleteFolder(folder);
        }
    }
}
