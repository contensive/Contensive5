using Contensive.Processor.Models.Domain;
using Newtonsoft.Json;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;


namespace Contensive.Processor.Controllers {
    //
    // =========================================================================================
    /// <summary>
    /// Image resizing, cropping, and padding controller.
    ///
    /// This controller provides two primary operations for fitting images into layout "holes":
    ///
    /// <para><b>ResizeAndCrop</b> — Resize the image so its smallest dimension fills the hole,
    /// then crop the overflow on the larger dimension (centered). Use when the hole must be
    /// completely filled with no letterboxing.</para>
    ///
    /// <para><b>ResizeAndPad</b> — Resize the image so its largest dimension fits the hole,
    /// then pad the remaining space with transparency. Use when the entire image must be
    /// visible within the hole.</para>
    ///
    /// <para><b>How holeWidth and holeHeight interact:</b></para>
    /// <list type="bullet">
    ///   <item><b>Both > 0:</b> The image is resized to fill (crop) or fit (pad) the exact
    ///   hole dimensions. The aspect ratio of the hole determines where cropping or padding
    ///   occurs. The caller typically derives one dimension from the other using an aspect
    ///   ratio (e.g., 16:9 → holeHeight = holeWidth * 9 / 16).</item>
    ///   <item><b>One dimension is 0:</b> The image is resized proportionally using only the
    ///   non-zero dimension. No cropping or padding is performed. The missing dimension is
    ///   calculated from the source image's natural aspect ratio. This is the "As-Is" mode
    ///   — the image keeps its original proportions, just scaled to the specified width or
    ///   height.</item>
    ///   <item><b>Both are 0:</b> No resize is performed; the original image path is returned.</item>
    ///   <item><b>Either is negative:</b> Invalid input; the original image path is returned
    ///   and an error is logged.</item>
    /// </list>
    ///
    /// <para><b>Typical caller pattern with aspect ratios:</b></para>
    /// <code>
    /// // Aspect ratio provided (e.g., 4:1) — calculate height from width and ratio
    /// int holeHeight = (int)(holeWidth / aspectRatio);  // both > 0 → resize + crop
    ///
    /// // As-Is (no aspect ratio) — pass height as 0
    /// int holeHeight = 0;  // width > 0, height = 0 → proportional resize, no crop
    /// </code>
    ///
    /// <para><b>Output file naming:</b> Resized images are saved alongside the original with
    /// a suffix: <c>{name}-{width}x{height}.{ext}</c> for crop, or
    /// <c>{name}-pad-{width}x{height}.{ext}</c> for pad. WebP variants use .webp extension
    /// regardless of source format.</para>
    ///
    /// <para><b>Caching:</b> The imageAltSizes parameter tracks which sizes have already been
    /// generated. On subsequent calls, the method returns the cached path without re-processing.
    /// The caller must persist this string and pass it on each call.</para>
    /// </summary>
    public sealed class ImageController {
        //
        public static List<string> supportedFileTypes = new() { ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bm", ".bmp", ".dip", ".webp" };
        //
        /// <summary>
        /// Source types SkiaSharp can read but not write. Their resized copies are saved as PNG.
        /// </summary>
        private static readonly List<string> savedAsPngFileTypes = new() { ".gif", ".bm", ".bmp", ".dip" };
        //
        //==========================================================================================
        /// <summary>
        /// Return the avatar CDN pathFilename for the current user, resized to the provided dimensions. 
        /// To use the returned pathFilename as a link, prefix it with CP.Http.CdnFilePathPrefixAbsolute.
        /// To access the file directly, use CP.CdnFiles.
        /// </summary>
        /// <param name="holeWidth">The width of the final image to be returned.</param>
        /// <param name="holeHeight">The height of the final image to be returned.</param>
        /// <returns></returns>
        public static string getAvatarCdnPathFilename(CoreController core, int holeWidth, int holeHeight) {
            return getAvatarCdnPathFilename(core, holeWidth, holeHeight, core.session.user.id);
        }
        //
        //==========================================================================================
        /// <summary>
        /// Return the avatar CDN pathFilename for the provided user, resized to the provided dimensions. 
        /// To use the returned pathFilename as a link, prefix it with CP.Http.CdnFilePathPrefixAbsolute.
        /// To access the file directly, use CP.CdnFiles.
        /// </summary>
        /// <param name="holeWidth">The width of the final image to be returned.</param>
        /// <param name="holeHeight">The height of the final image to be returned.</param>
        /// <param name="userId"></param>
        /// <returns></returns>
        public static string getAvatarCdnPathFilename(CoreController core, int holeWidth, int holeHeight, int userId) {
            string sql = "select thumbnailFilename,imageFilename from ccmembers where id=" + userId;
            string avatarPathFilename = "";
            using (var dt = core.db.executeQuery(sql)) {
                if (dt?.Rows != null) {
                    avatarPathFilename = GenericController.getText(dt.Rows[0][0]);
                    avatarPathFilename = string.IsNullOrEmpty(avatarPathFilename) ? avatarPathFilename : GenericController.getText(dt.Rows[0][1]);
                }
            }
            avatarPathFilename = string.IsNullOrEmpty(avatarPathFilename) ? avatarPathFilename : core.siteProperties.avatarDefaultPathFilename;
            return resizeAndCropNoTypeChange(core, avatarPathFilename, holeWidth, holeHeight);
        }
        // 
        // ====================================================================================================
        /// <summary>
        /// Return an image url (unix slash), resized and cropped to best fit the hole, in the same folder as the original with a suffix "-[width]x[height]".  
        /// AltSizeList is a list of sizes in the format [width]x[height].[ext]. If the required size is in this list, the url is created and returned without manipulation.
        /// if new image size is not in the altsizelist, a non-expiring cache is tested.
        /// if not in cache, the physical file is tested. 
        /// Else Resize the image and save back to the image's record
        /// </summary>
        /// <param name="core"></param>
        /// <param name="imageCdnPathFilename">An image file in cdnFiles</param>
        /// <param name="holeWidth">The width of the space to fit the image</param>
        /// <param name="holeHeight">The height of the space to fit the image</param>
        /// <param name="imageAltSizeList">
        /// A List starting with the filename, followed by a list of alternate image sizes available in the same path as the image, in the format widthxheight, like '10x20' and '30x40'.
        /// When returned, the caller should check that the filename did not change, and that the list length did not change. If there is a change, the list should be saved for next call.
        /// </param>
        /// <returns></returns>
        public static string resizeAndCropNoTypeChange(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight, ref string imageAltSizes, out bool isNewSize)
            => resize(core, imageCdnPathFilename, holeWidth, holeHeight, ref imageAltSizes, false, true, out isNewSize);
        //
        public static string resizeAndPadNoTypeChange(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight, ref string imageAltSizes, out bool isNewSize)
            => resize(core, imageCdnPathFilename, holeWidth, holeHeight, ref imageAltSizes, false, false, out  isNewSize);
        //
        //====================================================================================================
        /// <summary>
        /// Return an image url (unix slash), resized and cropped to best fit the hole, in the same folder as the original with a suffix "-[width]x[height]". 
        /// </summary>
        /// <param name="core"></param>
        /// <param name="imageCdnPathFilename"></param>
        /// <param name="holeWidth"></param>
        /// <param name="holeHeight"></param>
        /// <returns></returns>
        public static string resizeAndCropNoTypeChange(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight) {
            string imageAltSizes = "";
            return resize(core, imageCdnPathFilename, holeWidth, holeHeight, ref imageAltSizes, false, true, out bool _);
        }
        // 
        public static string resizeAndPadNoTypeChange(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight) {
            string imageAltSizes = "";
            return resize(core, imageCdnPathFilename, holeWidth, holeHeight, ref imageAltSizes, false, false, out bool _);
        }

        // 
        // ====================================================================================================
        /// <summary>
        /// Return an image url (unix slash), resized and cropped to best fit the hole, in the same folder as the original with a suffix "-[width]x[height]".  
        /// AltSizeList is a list of sizes in the format [width]x[height]. If the required size is in this list, the url is created and returned without manipulation.
        /// if new image size is not in the altsizelist, a non-expiring cache is tested.
        /// if not in cache, the physical file is tested. 
        /// Else Resize the image and save back to the image's record
        /// </summary>
        /// <param name="core"></param>
        /// <param name="imageCdnPathFilename">An image file in cdnFiles</param>
        /// <param name="holeWidth">The width of the space to fit the image</param>
        /// <param name="holeHeight">The height of the space to fit the image</param>
        /// <param name="imageAltSizeList">
        /// A List starting with the filename, followed by a list of alternate image sizes available in the same path as the image, in the format widthxheight, like '10x20' and '30x40'.
        /// When returned, the caller should check that the filename did not change, and that the list length did not change. If there is a change, the list should be saved for next call.
        /// </param>
        /// <returns></returns>
        public static string resizeAndCrop(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight, ref string imageAltSizes, out bool isNewSize)
            => resize(core, imageCdnPathFilename, holeWidth, holeHeight, ref imageAltSizes, true, true, out  isNewSize);
        //
        /// <summary>
        /// Return a webp image url (unix slash), resized and cropped to best fit the hole, in the same folder as the original with a suffix "-pad-[width]x[height]". 
        /// </summary>
        /// <param name="core"></param>
        /// <param name="imageCdnPathFilename"></param>
        /// <param name="holeWidth"></param>
        /// <param name="holeHeight"></param>
        /// <param name="imageAltSizeList"></param>
        /// <returns></returns>
        public static string resizeAndPad(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight, ref string imageAltSizes, out bool isNewSize)
            => resize(core, imageCdnPathFilename, holeWidth, holeHeight, ref imageAltSizes, true, false, out  isNewSize);
        //
        //====================================================================================================
        /// <summary>
        /// Return a webp image url (unix slash), resized and cropped to best fit the hole, in the same folder as the original with a suffix "-[width]x[height]". 
        /// </summary>
        /// <param name="core"></param>
        /// <param name="imageCdnPathFilename"></param>
        /// <param name="holeWidth"></param>
        /// <param name="holeHeight"></param>
        /// <returns></returns>
        public static string resizeAndCrop(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight) {
            string imageAltSizes = "";
            return resize(core, imageCdnPathFilename, holeWidth, holeHeight, ref imageAltSizes, true, true, out bool _);
        }

        //
        /// <summary>
        /// Return a webp image url (unix slash), resized and cropped to best fit the hole, in the same folder as the original with a suffix "-pad-[width]x[height]". 
        /// </summary>
        /// <param name="core"></param>
        /// <param name="imageCdnPathFilename"></param>
        /// <param name="holeWidth"></param>
        /// <param name="holeHeight"></param>
        /// <returns></returns>
        public static string resizeAndPad(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight) {
            string imageAltSizes = "";
            return resize(core, imageCdnPathFilename, holeWidth, holeHeight, ref imageAltSizes, true, false, out bool _);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Core image resize method used by all public ResizeAndCrop/ResizeAndPad variants.
        ///
        /// <para><b>When both holeWidth and holeHeight are provided (both > 0):</b></para>
        /// <list type="bullet">
        ///   <item>If cropOrPad is true: resizes the image so its smallest dimension fills the hole,
        ///   then crops the overflow on the larger dimension, centered.</item>
        ///   <item>If cropOrPad is false: resizes the image so its largest dimension fits the hole,
        ///   then pads the remaining space with transparency.</item>
        /// </list>
        ///
        /// <para><b>When one dimension is 0 (holeWidth=0 or holeHeight=0):</b></para>
        /// <para>The image is resized proportionally using only the non-zero dimension. The other
        /// dimension is calculated from the source image's natural aspect ratio. No cropping or
        /// padding is performed regardless of the cropOrPad flag. The image is never scaled up.</para>
        ///
        /// <para><b>When both dimensions are 0:</b> Returns the original image path unchanged.</para>
        /// </summary>
        /// <param name="core">Contensive core controller</param>
        /// <param name="imageCdnPathFilename">CDN path to the source image file</param>
        /// <param name="holeWidth">Target width in pixels, or 0 for proportional sizing</param>
        /// <param name="holeHeight">Target height in pixels, or 0 for proportional sizing</param>
        /// <param name="imageAltSizes">JSON string tracking generated sizes (v2 format). Legacy comma-delimited format is converted on-the-fly.</param>
        /// <param name="saveAsWebP">If true, output is saved as .webp regardless of source format</param>
        /// <param name="cropOrPad">If true, resize to fill and crop overflow. If false, resize to fit and pad remainder.
        /// Ignored when one dimension is 0 (proportional resize, no crop or pad).</param>
        /// <param name="isNewSize">Set to true if a new resized variant was created (caller should persist imageAltSizes)</param>
        /// <returns>CDN path to the resized image (unix slashes), or the original path if no resize was needed</returns>
        private static string resize(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight, ref string imageAltSizes, bool saveAsWebP, bool cropOrPad, out bool isNewSize) {
            // 
            isNewSize = false;
            try {
                // 
                // -- argument testing, if image not set, return blank
                if (string.IsNullOrEmpty(imageCdnPathFilename))
                    return "";
                // 
                // -- argument testing, width and height must be >=0
                if ((holeHeight < 0) || (holeWidth < 0)) {
                    logger.Error(new ArgumentException("Image resize/crop size must be >0, width [" + holeWidth + "], height [" + holeHeight + "]"), $"{core.logCommonMessage}");
                    return imageCdnPathFilename.Replace(@"\", "/");
                }
                // 
                // -- if no resize required, return full url
                if (holeHeight.Equals(0) & holeWidth.Equals(0))
                    return imageCdnPathFilename.Replace(@"\", "/");
                // 
                // -- get filename without extension, and extension, and altsizelist prefix (remove parsing characters)
                // -- GIF and BMP cannot be written, so their resized copies are PNG
                string sourceExt = Path.GetExtension(imageCdnPathFilename).ToLowerInvariant();
                string filenameExt = saveAsWebP ? ".webp" : savedAsPngFileTypes.Contains(sourceExt) ? ".png" : sourceExt;
                string filePath = FileController.getPath(imageCdnPathFilename);
                string filenameNoext = Path.GetFileNameWithoutExtension(imageCdnPathFilename);
                string altSizeFilename = (filenameNoext + filenameExt).Replace(",", "_").Replace("-", "_").Replace("x", "_");
                string cropOrPadPrefix = cropOrPad ? "" : "pad-";
                string imageAltsize = $"{cropOrPadPrefix}{holeWidth}x{holeHeight}";
                string newImageFilename = $"{filePath}{filenameNoext}-{imageAltsize}{filenameExt}";
                //
                if (!supportedFileTypes.Contains(sourceExt)) {
                    //
                    // -- unsupported image type, return original
                    return imageCdnPathFilename.Replace(@"\", "/");
                }
                //
                // -- parse the alt size list (handles both JSON v2 and legacy comma-delimited formats)
                var altSizeModel = parseAltSizeList(imageAltSizes, imageCdnPathFilename);
                //
                // -- check if the image is in the altSizeList (fast lookup)
                // -- the entry's file type must match too: GIF and BMP sizes made before the switch to PNG output are not reused
                var existingEntry = altSizeModel.sizes.Find(e => e.w == holeWidth && e.h == holeHeight && e.crop == cropOrPad
                    && (string.IsNullOrEmpty(e.f) || e.f.EndsWith(filenameExt, StringComparison.OrdinalIgnoreCase)));
                if (existingEntry != null) {
                    //
                    // -- altSizeList shows the image exists
                    // -- if actual dimensions are unknown (legacy or version 2 data), read the file once to populate them
                    // -- and report isNewSize so the caller saves the corrected list
                    if (existingEntry.ah == 0 || existingEntry.aw == 0) {
                        populateActualDimensions(core, existingEntry, newImageFilename);
                        string correctedAltSizes = serializeAltSizeList(altSizeModel);
                        if (!string.Equals(correctedAltSizes, imageAltSizes, StringComparison.Ordinal)) {
                            imageAltSizes = correctedAltSizes;
                            isNewSize = true;
                        }
                    }
                    return newImageFilename.Replace(@"\", "/");
                }
                //
                // -- use cache to determine if this image size exists (fastest after list check)
                string imageExistsKey = "fileExists-" + newImageFilename;
                if (core.cache.getBoolean(imageExistsKey)) {
                    //
                    // -- cached as existing, add to model and return
                    var cacheEntry = new ImageAltSizeEntry {
                        w = holeWidth, h = holeHeight, ah = 0, aw = holeWidth,
                        f = $"{cropOrPadPrefix}{holeWidth}x{holeHeight}{filenameExt}",
                        crop = cropOrPad
                    };
                    populateActualDimensions(core, cacheEntry, newImageFilename);
                    altSizeModel.sizes.Add(cacheEntry);
                    imageAltSizes = serializeAltSizeList(altSizeModel);
                    isNewSize = true;
                    return newImageFilename.Replace(@"\", "/");
                }
                //
                // -- check if the file actually exists on disk (slowest)
                if (core.cdnFiles.fileExists(newImageFilename)) {
                    //
                    // -- image exists, add to model, cache, and return
                    var fileEntry = new ImageAltSizeEntry {
                        w = holeWidth, h = holeHeight, ah = 0, aw = holeWidth,
                        f = $"{cropOrPadPrefix}{holeWidth}x{holeHeight}{filenameExt}",
                        crop = cropOrPad
                    };
                    populateActualDimensions(core, fileEntry, newImageFilename);
                    altSizeModel.sizes.Add(fileEntry);
                    imageAltSizes = serializeAltSizeList(altSizeModel);
                    isNewSize = true;
                    core.cache.storeObject(imageExistsKey, true);
                    return newImageFilename.Replace(@"\", "/");
                }
                //
                // -- future actions will open this file. Verify it exists to prevent hard errors
                if (!core.cdnFiles.fileExists(imageCdnPathFilename)) {
                    logger.Error(new ArgumentException("Image.getBestFit called but source file not found, imagePathFilename [" + imageCdnPathFilename + "]"), $"{core.logCommonMessage}");
                    return imageCdnPathFilename.Replace(@"\", "/");
                }
                //
                // -- decode the source. A file that cannot be decoded (unknown format, corrupt or truncated) gets a placeholder
                core.cdnFiles.copyFileRemoteToLocal(imageCdnPathFilename);
                using SKBitmap image = decodeImage(core.cdnFiles.localAbsRootPath + imageCdnPathFilename.Replace("/", @"\"));
                if (image == null) {
                    logger.Warn($"{core.logCommonMessage},Image file could not be decoded (unknown format, corrupt or truncated) [{imageCdnPathFilename}]");
                    return createPlaceholderImage(core, imageCdnPathFilename, holeWidth, holeHeight);
                }
                //
                // -- if image load issue, return un-resized
                if (image.Width.Equals(0) || image.Height.Equals(0)) {
                    return imageCdnPathFilename.Replace(@"\", "/");
                }
                //
                // -- work out the output canvas, the part of the source used, and where it is drawn. Default: the source unchanged
                int canvasWidth = image.Width;
                int canvasHeight = image.Height;
                SKRect sourceRect = SKRect.Create(0, 0, image.Width, image.Height);
                SKRect destRect = SKRect.Create(0, 0, image.Width, image.Height);
                if (holeWidth.Equals(0) || holeHeight.Equals(0)) {
                    //
                    // -- one dimension is 0: resize proportionally by the provided dimension, no crop
                    int targetWidth;
                    int targetHeight;
                    if (holeWidth.Equals(0)) {
                        //
                        // -- resize to height, calculate width proportionally
                        targetHeight = holeHeight;
                        targetWidth = Convert.ToInt32(image.Width * (holeHeight / (double)image.Height));
                    } else {
                        //
                        // -- resize to width, calculate height proportionally
                        targetWidth = holeWidth;
                        targetHeight = Convert.ToInt32(image.Height * (holeWidth / (double)image.Width));
                    }
                    if (targetWidth < 1) { targetWidth = 1; }
                    if (targetHeight < 1) { targetHeight = 1; }
                    //
                    // -- only resize if the target is smaller than the original
                    if (targetWidth < image.Width || targetHeight < image.Height) {
                        canvasWidth = targetWidth;
                        canvasHeight = targetHeight;
                        destRect = SKRect.Create(0, 0, targetWidth, targetHeight);
                    }
                } else {
                    //
                    // -- both dimensions provided: resize and crop/pad
                    //
                    // -- determine the scale ratio for each axis
                    double widthRatio = holeWidth / (double)image.Width;
                    double heightRatio = holeHeight / (double)image.Height;
                    //
                    // -- crop fills the hole (larger ratio), pad fits inside it (smaller ratio)
                    bool resizeToWidth = cropOrPad ? widthRatio > heightRatio : heightRatio > widthRatio;
                    //
                    // -- determine the final size of the resized image (to be cropped or padded next)
                    int finalWidth;
                    int finalHeight;
                    if (resizeToWidth) {
                        finalWidth = holeWidth;
                        finalHeight = Convert.ToInt32(image.Height * widthRatio);
                    } else {
                        finalWidth = Convert.ToInt32(image.Width * heightRatio);
                        finalHeight = holeHeight;
                    }
                    if (finalHeight >= image.Height) {
                        //
                        // -- the hole is larger than the image: do not scale up, only crop or pad to the hole's proportions
                        int cropWidth;
                        int cropHeight;
                        if (resizeToWidth) {
                            //
                            // -- use image width, crop off (or pad) the height
                            cropWidth = image.Width;
                            cropHeight = Convert.ToInt32(image.Width * holeHeight / (double)holeWidth);
                        } else {
                            //
                            // -- use image height, crop off (or pad) the width
                            cropHeight = image.Height;
                            cropWidth = Convert.ToInt32(image.Height * holeWidth / (double)holeHeight);
                        }
                        if ((!cropWidth.Equals(0)) & (!cropHeight.Equals(0))) {
                            canvasWidth = cropWidth;
                            canvasHeight = cropHeight;
                            if (cropOrPad) {
                                //
                                // -- crop: the centered part of the image with the hole's proportions
                                int cropX = Convert.ToInt32((image.Width - cropWidth) / (double)2);
                                int cropY = Convert.ToInt32((image.Height - cropHeight) / (double)2);
                                sourceRect = SKRect.Create(cropX, cropY, cropWidth, cropHeight);
                                destRect = SKRect.Create(0, 0, cropWidth, cropHeight);
                            } else {
                                //
                                // -- pad: the whole image, unscaled, centered on a transparent canvas with the hole's proportions
                                destRect = SKRect.Create((cropWidth - image.Width) / 2, (cropHeight - image.Height) / 2, image.Width, image.Height);
                            }
                        }
                    } else {
                        //
                        // -- resize smaller to the final size, centered on a hole-sized canvas.
                        // -- crop: the final size overflows the hole and the overflow is cut off; pad: it fits and the rest is transparent
                        canvasWidth = holeWidth;
                        canvasHeight = holeHeight;
                        destRect = SKRect.Create((holeWidth - finalWidth) / 2, (holeHeight - finalHeight) / 2, finalWidth, finalHeight);
                    }
                }
                //
                // -- draw, save the resized/cropped image to the new filename and upload
                using (SKBitmap output = renderImage(image, canvasWidth, canvasHeight, sourceRect, destRect, isJpegFileType(filenameExt))) {
                    saveImage(output, core.cdnFiles.convertRelativeToLocalAbsPath(newImageFilename.Replace("/", @"\")), filenameExt);
                    core.cdnFiles.copyFileLocalToRemote(newImageFilename);
                    //
                    // -- save the new size back to the model and cache
                    // -- aw/ah are the size of the file just saved (crop and pad never upscale, so it can differ from the hole)
                    altSizeModel.sizes.Add(new ImageAltSizeEntry {
                        w = holeWidth,
                        h = holeHeight,
                        ah = output.Height,
                        aw = output.Width,
                        f = $"{cropOrPadPrefix}{holeWidth}x{holeHeight}{filenameExt}",
                        crop = cropOrPad
                    });
                }
                imageAltSizes = serializeAltSizeList(altSizeModel);
                isNewSize = true;
                core.cache.storeObject(imageExistsKey, true);
                return newImageFilename.Replace(@"\", "/");
            } catch (Exception ex) {
                //
                // -- unknown exception
                logger.Error(ex, $"{core.logCommonMessage}");
                return imageCdnPathFilename;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Decode an image file to an RGBA bitmap (first frame for animated GIF).
        /// Returns null when the file is not a supported image, or is corrupt or truncated.
        /// </summary>
        private static SKBitmap decodeImage(string localAbsPathFilename) {
            using var codec = SKCodec.Create(localAbsPathFilename);
            if (codec == null) { return null; }
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            var bitmap = new SKBitmap(info);
            if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success) {
                bitmap.Dispose();
                return null;
            }
            return bitmap;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Draw sourceRect of the image into destRect of a new canvas. The canvas starts transparent,
        /// or white for JPEG output (JPEG has no alpha, so transparent padding would otherwise turn black).
        /// Scaling down uses mipmaps so large reductions do not alias.
        /// </summary>
        private static SKBitmap renderImage(SKBitmap image, int canvasWidth, int canvasHeight, SKRect sourceRect, SKRect destRect, bool opaqueBackground) {
            var output = new SKBitmap(new SKImageInfo(canvasWidth, canvasHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(output);
            canvas.Clear(opaqueBackground ? SKColors.White : SKColors.Transparent);
            bool scaleDown = destRect.Width < sourceRect.Width || destRect.Height < sourceRect.Height;
            var sampling = scaleDown ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
            using var sourceImage = SKImage.FromBitmap(image);
            canvas.DrawImage(sourceImage, sourceRect, destRect, sampling);
            canvas.Flush();
            return output;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Encode the bitmap by file extension (.webp, .jpg/.jpeg/.jfif, otherwise PNG) and write it to the local file.
        /// Lossy formats use quality 75.
        /// </summary>
        private static void saveImage(SKBitmap bitmap, string localAbsPathFilename, string fileExt) {
            var format = fileExt.Equals(".webp", StringComparison.OrdinalIgnoreCase) ? SKEncodedImageFormat.Webp
                : isJpegFileType(fileExt) ? SKEncodedImageFormat.Jpeg
                : SKEncodedImageFormat.Png;
            using var skImage = SKImage.FromBitmap(bitmap);
            using var data = skImage.Encode(format, 75);
            if (data == null) {
                throw new InvalidOperationException($"Image encode to {format} failed for [{localAbsPathFilename}]");
            }
            using var stream = File.Create(localAbsPathFilename);
            data.SaveTo(stream);
        }
        //
        private static bool isJpegFileType(string fileExt) => fileExt.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || fileExt.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) || fileExt.Equals(".jfif", StringComparison.OrdinalIgnoreCase);
        //
        //====================================================================================================
        /// <summary>
        /// Create a solid gray placeholder PNG for an invalid/corrupt image.
        /// Saved alongside the original so it is only generated once per size.
        /// </summary>
        private static string createPlaceholderImage(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight) {
            try {
                int width = holeWidth > 0 ? holeWidth : 200;
                int height = holeHeight > 0 ? holeHeight : 200;
                string filePath = FileController.getPath(imageCdnPathFilename);
                string filenameNoExt = Path.GetFileNameWithoutExtension(imageCdnPathFilename);
                string placeholderFilename = $"{filePath}{filenameNoExt}-placeholder-{width}x{height}.png";
                string localAbsPath = core.cdnFiles.convertRelativeToLocalAbsPath(placeholderFilename.Replace("/", @"\"));
                if (!core.cdnFiles.fileExists(placeholderFilename)) {
                    using var placeholderImage = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
                    placeholderImage.Erase(new SKColor(224, 224, 224, 255));
                    saveImage(placeholderImage, localAbsPath, ".png");
                    core.cdnFiles.copyFileLocalToRemote(placeholderFilename);
                }
                return placeholderFilename.Replace(@"\", "/");
            } catch (Exception ex) {
                //
                // -- if placeholder creation fails, fall back to original path
                logger.Error(ex, $"{core.logCommonMessage},Failed to create placeholder image for [{imageCdnPathFilename}]");
                return imageCdnPathFilename.Replace(@"\", "/");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Resize and crop, returning actual output dimensions along with the path.
        /// Used by cp.Image.ResizeAndCropWithDimensions.
        /// </summary>
        public static BaseClasses.CPImageBaseClass.ImageResizeResult resizeAndCropWithDimensions(CoreController core, string imageCdnPathFilename, int holeWidth, int holeHeight, ref string imageAltSizes) {
            string path = resize(core, imageCdnPathFilename, holeWidth, holeHeight, ref imageAltSizes, true, true, out bool isNewSize);
            var model = parseAltSizeList(imageAltSizes, imageCdnPathFilename);
            var entry = model.sizes.Find(e => e.w == holeWidth && e.h == holeHeight && e.crop);
            return new BaseClasses.CPImageBaseClass.ImageResizeResult {
                path = path,
                width = entry?.aw ?? holeWidth,
                height = entry?.ah ?? holeHeight,
                isNewSize = isNewSize
            };
        }
        //
        //====================================================================================================
        /// <summary>
        /// Generate responsive srcset/sizes attributes for the given image.
        /// Used by cp.Image.GetImgSrcSet.
        /// </summary>
        public static BaseClasses.CPImageBaseClass.ImgSrcSetResult getImgSrcSet(CoreController core, string imagePathFilename, int holeWidth, int holeHeight, ref string imageAltSizes) {
            try {
                var result = new BaseClasses.CPImageBaseClass.ImgSrcSetResult();
                if (string.IsNullOrWhiteSpace(imagePathFilename)) {
                    return result;
                }
                //
                // -- determine breakpoint widths based on holeWidth
                var breakpointWidths = getBreakpointWidths(holeWidth);
                //
                // -- generate resized variants at each breakpoint
                var srcsetParts = new List<string>();
                string largestSrc = "";
                int largestActualWidth = 0;
                int largestActualHeight = 0;
                foreach (int bpWidth in breakpointWidths) {
                    int bpHeight = 0;
                    if (holeHeight > 0 && holeWidth > 0) {
                        bpHeight = (int)Math.Round((double)bpWidth * holeHeight / holeWidth);
                    }
                    string resizedPath = resize(core, imagePathFilename, bpWidth, bpHeight, ref imageAltSizes, true, true, out _);
                    string fullUrl = HttpController.getCdnFilePathPrefix(core) + resizedPath.Replace(" ", "%20");
                    srcsetParts.Add($"{fullUrl} {bpWidth}w");
                    largestSrc = fullUrl;
                    //
                    // -- track dimensions from the largest breakpoint
                    var model = parseAltSizeList(imageAltSizes, imagePathFilename);
                    var entry = model.sizes.Find(e => e.w == bpWidth && e.h == bpHeight && e.crop);
                    if (entry != null) {
                        largestActualWidth = entry.aw;
                        largestActualHeight = entry.ah;
                    }
                }
                //
                // -- assemble result
                result.src = largestSrc;
                result.srcset = string.Join(", ", srcsetParts);
                result.sizes = $"(max-width: {holeWidth}px) 100vw, {holeWidth}px";
                result.imageWidth = largestActualWidth > 0 ? largestActualWidth : holeWidth;
                result.imageHeight = largestActualHeight;
                return result;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Determine the set of breakpoint widths to generate based on the maximum display width.
        /// Keeps the number of resize operations bounded (max 4 variants).
        /// </summary>
        private static List<int> getBreakpointWidths(int holeWidth) {
            var widths = new List<int>();
            if (holeWidth <= 400) {
                widths.Add(holeWidth);
            } else if (holeWidth <= 800) {
                widths.Add(holeWidth / 2);
                widths.Add(holeWidth);
            } else if (holeWidth <= 1600) {
                widths.Add(400);
                int halfWidth = holeWidth / 2;
                if (halfWidth != 400) {
                    widths.Add(halfWidth);
                }
                widths.Add(holeWidth);
            } else {
                widths.Add(400);
                widths.Add(800);
                widths.Add(1200);
                if (holeWidth != 1200) {
                    widths.Add(holeWidth);
                }
            }
            return widths;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Parse imageAltSizes string, handling both JSON (v2) and legacy comma-delimited formats.
        /// If legacy format is detected, converts to JSON on-the-fly.
        /// </summary>
        internal static ImageAltSizeListModel parseAltSizeList(string imageAltSizes, string imageCdnPathFilename) {
            if (string.IsNullOrWhiteSpace(imageAltSizes)) {
                return new ImageAltSizeListModel { src = imageCdnPathFilename };
            }
            string trimmed = imageAltSizes.TrimStart();
            if (trimmed.StartsWith("{")) {
                //
                // -- JSON format
                try {
                    var model = JsonConvert.DeserializeObject<ImageAltSizeListModel>(imageAltSizes);
                    if (model == null) {
                        return new ImageAltSizeListModel { src = imageCdnPathFilename };
                    }
                    //
                    // -- verify source matches; if not, image was re-uploaded, reset
                    if (!string.Equals(model.src, imageCdnPathFilename, StringComparison.OrdinalIgnoreCase)) {
                        return new ImageAltSizeListModel { src = imageCdnPathFilename };
                    }
                    //
                    // -- before version 3, aw/ah could hold the source or requested size; mark them unknown so they are read from the file when used
                    if (model.version < ImageAltSizeListModel.currentVersion) {
                        foreach (var entry in model.sizes) {
                            entry.aw = 0;
                            entry.ah = 0;
                        }
                        model.version = ImageAltSizeListModel.currentVersion;
                    }
                    return model;
                } catch {
                    return new ImageAltSizeListModel { src = imageCdnPathFilename };
                }
            }
            //
            // -- legacy comma-delimited format: convert on-the-fly
            var result = new ImageAltSizeListModel();
            var parts = imageAltSizes.Split(',');
            if (parts.Length > 0) {
                result.src = parts[0].Trim();
                //
                // -- verify source matches
                if (!string.Equals(result.src, imageCdnPathFilename, StringComparison.OrdinalIgnoreCase)) {
                    return new ImageAltSizeListModel { src = imageCdnPathFilename };
                }
                for (int i = 1; i < parts.Length; i++) {
                    string entry = parts[i].Trim();
                    if (string.IsNullOrEmpty(entry)) { continue; }
                    //
                    // -- entry format: [pad-]WIDTHxHEIGHT.ext
                    // -- aw/ah are unknown (0) so they are read from the file when used
                    bool isCrop = true;
                    string sizePart = entry;
                    if (sizePart.StartsWith("pad-")) {
                        isCrop = false;
                        sizePart = sizePart.Substring(4);
                    }
                    //
                    // -- strip extension
                    int dotPos = sizePart.LastIndexOf('.');
                    if (dotPos > 0) {
                        sizePart = sizePart.Substring(0, dotPos);
                    }
                    int xPos = sizePart.IndexOf('x');
                    if (xPos > 0
                        && int.TryParse(sizePart.Substring(0, xPos), out int w)
                        && int.TryParse(sizePart.Substring(xPos + 1), out int h)) {
                        result.sizes.Add(new ImageAltSizeEntry {
                            w = w,
                            h = h,
                            ah = 0,
                            aw = 0,
                            f = entry,
                            crop = isCrop
                        });
                    }
                }
            }
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// For cache-hit entries where actual dimensions are unknown (ah==0 or aw==0),
        /// read the existing resized file from CDN to populate actual width and height.
        /// This is a one-time cost per entry — once ah/aw are stored in JSON, subsequent
        /// lookups skip this step.
        /// </summary>
        private static void populateActualDimensions(CoreController core, ImageAltSizeEntry entry, string imageFilePath) {
            if (entry.ah > 0 && entry.aw > 0) { return; }
            try {
                core.cdnFiles.copyFileRemoteToLocal(imageFilePath);
                string localPath = core.cdnFiles.localAbsRootPath + imageFilePath.Replace("/", @"\");
                if (!File.Exists(localPath)) { return; }
                using var codec = SKCodec.Create(localPath);
                if (codec != null) {
                    entry.aw = codec.Info.Width;
                    entry.ah = codec.Info.Height;
                }
            } catch (Exception ex) {
                logger.Warn(ex, $"populateActualDimensions failed for [{imageFilePath}]");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Serialize the alt size list model back to its JSON string form.
        /// </summary>
        internal static string serializeAltSizeList(ImageAltSizeListModel model) {
            return JsonConvert.SerializeObject(model, Formatting.None);
        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}
