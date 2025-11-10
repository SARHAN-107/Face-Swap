using OpenCvSharp;
using DlibDotNet;
using System.Linq;
using CvPoint = OpenCvSharp.Point;

namespace FacialAI_Demo.Services
{
    public class FaceSwapService
    {
        private readonly string _modelPath;
        private readonly ILogger<FaceSwapService> _logger;

        public FaceSwapService(ILogger<FaceSwapService> logger, IConfiguration configuration)
        {
            _logger = logger;
            _modelPath = configuration["FaceSwap:ModelPath"] ?? "Models/shape_predictor_68_face_landmarks.dat";
        }

        public async Task<byte[]?> SwapFaceAsync(
            byte[] childImageBytes, 
            byte[] templateImageBytes, 
            CvPoint? centerPoint = null, 
            double headScale = 1.0, 
            bool useSeamlessClone = true,
            bool cartoonMode = false)
        {
            return await Task.Run(() =>
            {
                try
                {
                    // Save images temporarily
                    var tempChildPath = Path.GetTempFileName() + ".png";
                    var tempTemplatePath = Path.GetTempFileName() + ".png";
                    var tempResultPath = Path.GetTempFileName() + ".png";

                    try
                    {
                        File.WriteAllBytes(tempChildPath, childImageBytes);
                        File.WriteAllBytes(tempTemplatePath, templateImageBytes);

                        // Load Dlib model
                        if (!File.Exists(_modelPath))
                        {
                            _logger.LogError($"Model file not found at: {_modelPath}");
                            return null;
                        }

                        using (var shapePredictor = ShapePredictor.Deserialize(_modelPath))
                        using (var faceDetector = Dlib.GetFrontalFaceDetector())
                        {
                            _logger.LogInformation("Models loaded. Starting processing...");

                            // Load child image with Dlib for face detection
                            using (var childImgDlib = Dlib.LoadImage<RgbPixel>(tempChildPath))
                            {
                                // Detect face
                                var faces = faceDetector.Operator(childImgDlib);
                                if (faces.Length == 0)
                                {
                                    _logger.LogError("No face found in the uploaded image");
                                    return null;
                                }
                                var faceRect = faces[0];

                                // Detect 68 facial landmarks
                                var shape = shapePredictor.Detect(childImgDlib, faceRect);

                                // Convert points from Dlib to OpenCV
                                var landmarksPoints = Enumerable.Range(0, (int)shape.Parts)
                                                        .Select(i => shape.GetPart((uint)i))
                                                        .Select(p => new CvPoint(p.X, p.Y))
                                                        .ToArray();

                                // Load images with OpenCV
                                using (var childImgCv = Cv2.ImRead(tempChildPath, ImreadModes.Color))
                                using (var templateImg = Cv2.ImRead(tempTemplatePath, ImreadModes.Unchanged))
                                {
                                    // Calculate head region (larger than just face)
                                    var faceTop = landmarksPoints.Min(p => p.Y);
                                    var faceBottom = landmarksPoints.Max(p => p.Y);
                                    var faceLeft = landmarksPoints.Min(p => p.X);
                                    var faceRight = landmarksPoints.Max(p => p.X);
                                    
                                    var faceWidth = faceRight - faceLeft;
                                    var faceHeight = faceBottom - faceTop;
                                    
                                    // Expand region to include full head
                                    var headExpansion = 0.9; // 90% expansion for full head
                                    var topExpansion = (int)(faceHeight * headExpansion);
                                    var sideExpansion = (int)(faceWidth * 0.5);
                                    var bottomExpansion = (int)(faceHeight * 0.35);
                                    
                                    var headTop = Math.Max(0, faceTop - topExpansion);
                                    var headBottom = Math.Min(childImgCv.Height - 1, faceBottom + bottomExpansion);
                                    var headLeft = Math.Max(0, faceLeft - sideExpansion);
                                    var headRight = Math.Min(childImgCv.Width - 1, faceRight + sideExpansion);
                                    
                                    var headWidth = headRight - headLeft;
                                    var headHeight = headBottom - headTop;
                                    
                                    // Extract head region
                                    var headRect = new Rect(headLeft, headTop, headWidth, headHeight);
                                    var headImg = new Mat(childImgCv, headRect);
                                    
                                    // Create precise head mask using GrabCut or advanced techniques
                                    _logger.LogInformation("Creating head mask...");
                                    var headMask = CreateProfessionalHeadMask(headImg, landmarksPoints, headLeft, headTop);
                                    
                                    // Resize head and mask if scale is specified
                                    Mat finalHead = headImg.Clone();
                                    Mat finalMask = headMask.Clone();
                                    
                                    if (Math.Abs(headScale - 1.0) > 0.01)
                                    {
                                        var newWidth = (int)(headWidth * headScale);
                                        var newHeight = (int)(headHeight * headScale);
                                        
                                        Cv2.Resize(headImg, finalHead, new Size(newWidth, newHeight), 0, 0, InterpolationFlags.Lanczos4);
                                        Cv2.Resize(headMask, finalMask, new Size(newWidth, newHeight), 0, 0, InterpolationFlags.Lanczos4);
                                        
                                        headWidth = newWidth;
                                        headHeight = newHeight;
                                    }
                                    
                                    // Determine center point for placement
                                    CvPoint center;
                                    if (centerPoint.HasValue)
                                    {
                                        center = new CvPoint(centerPoint.Value.X, centerPoint.Value.Y);
                                    }
                                    else
                                    {
                                        // Try to detect face in template to find best position
                                        center = DetectTemplateHeadCenter(templateImg, faceDetector, shapePredictor) 
                                                 ?? new CvPoint(templateImg.Width / 2, templateImg.Height / 3);
                                    }

                                    Mat result;

                                    if (cartoonMode)
                                    {
                                        _logger.LogInformation("Using cartoon compositing mode...");
                                        var stylizedHead = ApplyCartoonStylization(finalHead);
                                        result = CompositeOnCartoonTemplate(stylizedHead, templateImg, finalMask, center);
                                        stylizedHead.Dispose();
                                    }
                                    else
                                    {
                                        if (useSeamlessClone)
                                        {
                                            _logger.LogInformation("Using Seamless Clone (Poisson Blending)...");
                                            result = ApplySeamlessClone(finalHead, templateImg, finalMask, center);
                                        }
                                        else
                                        {
                                            _logger.LogInformation("Using Alpha Blending...");
                                            result = ApplyAlphaBlending(finalHead, templateImg, finalMask, center);
                                        }
                                    }

                                    // Save result
                                    result.ImWrite(tempResultPath);
                                    _logger.LogInformation("Face/Head composite completed successfully!");

                                    // Clean up
                                    finalHead.Dispose();
                                    finalMask.Dispose();
                                    headMask.Dispose();
                                    headImg.Dispose();
                                    result.Dispose();

                                    // Read and return result
                                    return File.ReadAllBytes(tempResultPath);
                                }
                            }
                        }
                    }
                    finally
                    {
                        // Clean up temporary files
                        if (File.Exists(tempChildPath)) File.Delete(tempChildPath);
                        if (File.Exists(tempTemplatePath)) File.Delete(tempTemplatePath);
                        if (File.Exists(tempResultPath)) File.Delete(tempResultPath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error during face swap");
                    return null;
                }
            });
        }

        // CARTOON WORKFLOW --------------------------------------------------
        private Mat ApplyCartoonStylization(Mat src)
        {
            var color = new Mat();
            // Edge-preserving smoothing
            for (int i = 0; i < 4; i++)
                Cv2.BilateralFilter(src, color, 9, 75, 75);

            var gray = new Mat();
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
            Cv2.MedianBlur(gray, gray, 7);
            var edges = new Mat();
            Cv2.AdaptiveThreshold(gray, edges, 255, AdaptiveThresholdTypes.MeanC, ThresholdTypes.Binary, 9, 2);
            Cv2.CvtColor(edges, edges, ColorConversionCodes.GRAY2BGR);
            var dst = new Mat();
            Cv2.BitwiseAnd(color, edges, dst);
            gray.Dispose();
            edges.Dispose();
            color.Dispose();
            return dst;
        }

        private Mat CompositeOnCartoonTemplate(Mat head, Mat template, Mat mask, CvPoint center)
        {
            // Work on copy preserving alpha if present
            var result = template.Channels() == 4 ? template.Clone() : template.Clone();

            // Placement
            var x = center.X - head.Width / 2;
            var y = center.Y - head.Height / 2;
            x = Math.Max(0, Math.Min(result.Width - head.Width, x));
            y = Math.Max(0, Math.Min(result.Height - head.Height, y));

            var actualWidth = Math.Min(head.Width, result.Width - x);
            var actualHeight = Math.Min(head.Height, result.Height - y);
            if (actualWidth <= 0 || actualHeight <= 0) return result;

            var headToCopy = (actualWidth == head.Width && actualHeight == head.Height)
                ? head
                : new Mat(head, new Rect(0, 0, actualWidth, actualHeight));
            var maskToCopy = (actualWidth == mask.Width && actualHeight == mask.Height)
                ? mask
                : new Mat(mask, new Rect(0, 0, actualWidth, actualHeight));

            var roi = new Mat(result, new Rect(x, y, actualWidth, actualHeight));
            var normalizedMask = new Mat();
            maskToCopy.ConvertTo(normalizedMask, MatType.CV_32FC1, 1.0 / 255.0);

            for (int i = 0; i < actualHeight; i++)
            {
                for (int j = 0; j < actualWidth; j++)
                {
                    var alpha = normalizedMask.At<float>(i, j);
                    if (alpha <= 0.01) continue;
                    var srcPx = headToCopy.At<Vec3b>(i, j);
                    var dstPx = roi.At<Vec3b>(i, j);
                    dstPx.Item0 = (byte)(srcPx.Item0 * alpha + dstPx.Item0 * (1 - alpha));
                    dstPx.Item1 = (byte)(srcPx.Item1 * alpha + dstPx.Item1 * (1 - alpha));
                    dstPx.Item2 = (byte)(srcPx.Item2 * alpha + dstPx.Item2 * (1 - alpha));
                    roi.Set(i, j, dstPx);
                }
            }

            // Add bold outline to integrate with line art
            DrawHeadOutline(result, new Rect(x, y, actualWidth, actualHeight), maskToCopy);

            normalizedMask.Dispose();
            roi.Dispose();
            if (headToCopy != head) headToCopy.Dispose();
            if (maskToCopy != mask) maskToCopy.Dispose();
            return result;
        }

        private void DrawHeadOutline(Mat result, Rect placementRect, Mat mask)
        {
            try
            {
                var resizedMask = (mask.Width == placementRect.Width && mask.Height == placementRect.Height) ? mask : new Mat();
                if (resizedMask.Empty()) Cv2.Resize(mask, resizedMask, new Size(placementRect.Width, placementRect.Height));
                var edges = new Mat();
                Cv2.Canny(resizedMask, edges, 50, 150);
                var contours = Cv2.FindContoursAsArray(edges, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
                foreach (var c in contours)
                {
                    // Shift contour points to placement position
                    var shifted = c.Select(pt => new CvPoint(pt.X + placementRect.X, pt.Y + placementRect.Y)).ToArray();
                    Cv2.Polylines(result, new[] { shifted }, true, Scalar.Black, 3, LineTypes.AntiAlias);
                }
                edges.Dispose();
                if (resizedMask != mask) resizedMask.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Outline drawing failed");
            }
        }

        /// <summary>
        /// Creates a professional head mask with soft edges using multiple techniques
        /// </summary>
        private Mat CreateProfessionalHeadMask(Mat headImg, CvPoint[] landmarks, int offsetX, int offsetY)
        {
            var mask = new Mat(headImg.Size(), MatType.CV_8UC1, Scalar.Black);
            
            // Adjust landmarks to head region coordinates
            var adjustedLandmarks = landmarks.Select(p => new CvPoint(p.X - offsetX, p.Y - offsetY)).ToArray();
            
            // Filter landmarks to only include those within the head region
            adjustedLandmarks = adjustedLandmarks
                .Where(p => p.X >= 0 && p.X < headImg.Width && p.Y >= 0 && p.Y < headImg.Height)
                .ToArray();
            
            if (adjustedLandmarks.Length == 0)
            {
                // Fallback: create full mask
                mask.SetTo(Scalar.White);
                Cv2.GaussianBlur(mask, mask, new Size(31, 31), 15);
                return mask;
            }
            
            // Method 1: Create ellipse-based mask for head shape
            var faceCenter = new CvPoint(
                (adjustedLandmarks.Min(p => p.X) + adjustedLandmarks.Max(p => p.X)) / 2,
                (adjustedLandmarks.Min(p => p.Y) + adjustedLandmarks.Max(p => p.Y)) / 2
            );
            
            var faceWidth = adjustedLandmarks.Max(p => p.X) - adjustedLandmarks.Min(p => p.X);
            var faceHeight = adjustedLandmarks.Max(p => p.Y) - adjustedLandmarks.Min(p => p.Y);
            
            // Create larger ellipse to include hair and ears
            var ellipseSize = new Size((int)(faceWidth * 0.85), (int)(faceHeight * 1.1));
            
            // Shift center slightly up to better capture hair
            var ellipseCenter = new CvPoint(faceCenter.X, faceCenter.Y - (int)(faceHeight * 0.1));
            
            Cv2.Ellipse(mask, ellipseCenter, ellipseSize, 0, 0, 360, Scalar.White, -1);
            
            // Method 2: Try GrabCut for more precise segmentation (optional enhancement)
            try
            {
                var grabCutMask = ApplyGrabCut(headImg, adjustedLandmarks);
                if (grabCutMask != null)
                {
                    // Combine ellipse mask with GrabCut result
                    Cv2.BitwiseAnd(mask, grabCutMask, mask);
                    grabCutMask.Dispose();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "GrabCut failed, using ellipse mask only");
            }
            
            // Apply morphological operations to smooth the mask
            var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(15, 15));
            Cv2.MorphologyEx(mask, mask, MorphTypes.Close, kernel);
            Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);
            kernel.Dispose();
            
            // Create a copy of the solid mask for inner region
            var solidMask = mask.Clone();
            
            // Critical: Apply Gaussian blur ONLY to edges for soft transition
            // This preserves the sharp head in the center while creating smooth edges
            Cv2.GaussianBlur(mask, mask, new Size(31, 31), 10);
            
            // Create a feathered edge mask by keeping center sharp and blending edges
            var edgeMask = new Mat();
            Cv2.Erode(solidMask, edgeMask, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(30, 30)));
            
            // Combine: full opacity in center, gradient at edges
            for (int y = 0; y < mask.Rows; y++)
            {
                for (int x = 0; x < mask.Cols; x++)
                {
                    var centerVal = edgeMask.At<byte>(y, x);
                    if (centerVal > 128) // Keep center fully opaque
                    {
                        mask.Set(y, x, (byte)255);
                    }
                }
            }
            
            solidMask.Dispose();
            edgeMask.Dispose();
            
            return mask;
        }

        /// <summary>
        /// Applies GrabCut algorithm for precise foreground/background segmentation
        /// </summary>
        private Mat? ApplyGrabCut(Mat img, CvPoint[] landmarks)
        {
            try
            {
                // Create rectangle around face for GrabCut initialization
                var minX = landmarks.Min(p => p.X);
                var maxX = landmarks.Max(p => p.X);
                var minY = landmarks.Min(p => p.Y);
                var maxY = landmarks.Max(p => p.Y);
                
                // Add padding
                var padding = 20;
                var rect = new Rect(
                    Math.Max(0, minX - padding),
                    Math.Max(0, minY - padding),
                    Math.Min(img.Width - minX + padding, maxX - minX + 2 * padding),
                    Math.Min(img.Height - minY + padding, maxY - minY + 2 * padding)
                );
                
                // Ensure rect is valid
                if (rect.Width <= 0 || rect.Height <= 0 || 
                    rect.X + rect.Width > img.Width || 
                    rect.Y + rect.Height > img.Height)
                {
                    return null;
                }
                
                var mask = new Mat(img.Size(), MatType.CV_8UC1, Scalar.Black);
                var bgModel = new Mat();
                var fgModel = new Mat();
                
                // Apply GrabCut
                Cv2.GrabCut(img, mask, rect, bgModel, fgModel, 5, GrabCutModes.InitWithRect);
                
                // Convert mask: keep only definite and probable foreground
                var resultMask = new Mat(img.Size(), MatType.CV_8UC1);
                
                for (int y = 0; y < mask.Rows; y++)
                {
                    for (int x = 0; x < mask.Cols; x++)
                    {
                        var value = mask.At<byte>(y, x);
                        // GrabCutClasses: BGD=0, FGD=1, PR_BGD=2, PR_FGD=3
                        if (value == 1 || value == 3) // Definite or probable foreground
                        {
                            resultMask.Set(y, x, (byte)255);
                        }
                        else
                        {
                            resultMask.Set(y, x, (byte)0);
                        }
                    }
                }
                
                bgModel.Dispose();
                fgModel.Dispose();
                mask.Dispose();
                
                return resultMask;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Applies Seamless Clone (Poisson Blending) for professional results
        /// This method automatically adjusts colors and lighting
        /// </summary>
        private Mat ApplySeamlessClone(Mat head, Mat template, Mat mask, CvPoint center)
        {
            var result = template.Clone();
            
            try
            {
                // Create binary mask for SeamlessClone (it needs 0 or 255, no gradients)
                var binaryMask = new Mat();
                // Use higher threshold to preserve more of the head detail
                Cv2.Threshold(mask, binaryMask, 50, 255, ThresholdTypes.Binary);
                
                // Ensure center is within valid range
                var x = Math.Max(head.Width / 2, Math.Min(template.Width - head.Width / 2, center.X));
                var y = Math.Max(head.Height / 2, Math.Min(template.Height - head.Height / 2, center.Y));
                var adjustedCenter = new CvPoint(x, y);
                
                // Apply Seamless Clone with Normal Clone mode
                // This performs color correction and smooth blending automatically
                Cv2.SeamlessClone(head, result, binaryMask, adjustedCenter, result, SeamlessCloneMethods.NormalClone);
                
                binaryMask.Dispose();
                
                _logger.LogInformation("Seamless clone applied successfully");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Seamless clone failed, falling back to alpha blending");
                // Fallback to alpha blending
                result.Dispose();
                result = ApplyAlphaBlending(head, template, mask, center);
            }
            
            return result;
        }

        /// <summary>
        /// Applies Alpha Blending with soft edges for smooth integration
        /// </summary>
        private Mat ApplyAlphaBlending(Mat head, Mat template, Mat alphaMask, CvPoint center)
        {
            var result = template.Clone();
            
            // Calculate position to place head
            var x = center.X - head.Width / 2;
            var y = center.Y - head.Height / 2;
            
            // Ensure head is within bounds
            x = Math.Max(0, Math.Min(result.Width - head.Width, x));
            y = Math.Max(0, Math.Min(result.Height - head.Height, y));
            
            // Calculate actual dimensions if head exceeds boundaries
            var actualWidth = Math.Min(head.Width, result.Width - x);
            var actualHeight = Math.Min(head.Height, result.Height - y);
            
            if (actualWidth <= 0 || actualHeight <= 0)
            {
                _logger.LogWarning("Head doesn't fit in template, returning original");
                return result;
            }
            
            // Crop if needed
            var headToCopy = (actualWidth == head.Width && actualHeight == head.Height) 
                ? head 
                : new Mat(head, new Rect(0, 0, actualWidth, actualHeight));
            
            var maskToCopy = (actualWidth == alphaMask.Width && actualHeight == alphaMask.Height)
                ? alphaMask
                : new Mat(alphaMask, new Rect(0, 0, actualWidth, actualHeight));
            
            // Create ROI on result
            var roi = new Mat(result, new Rect(x, y, actualWidth, actualHeight));
            
            // Normalize alpha mask to 0.0 - 1.0 range
            var normalizedMask = new Mat();
            maskToCopy.ConvertTo(normalizedMask, MatType.CV_32FC1, 1.0 / 255.0);
            
            // Apply alpha blending formula: output = head * alpha + background * (1 - alpha)
            for (int i = 0; i < actualHeight; i++)
            {
                for (int j = 0; j < actualWidth; j++)
                {
                    var alpha = normalizedMask.At<float>(i, j);
                    
                    if (alpha > 0.01) // Only blend if not fully transparent
                    {
                        var headPixel = headToCopy.At<Vec3b>(i, j);
                        var bgPixel = roi.At<Vec3b>(i, j);
                        
                        // Alpha blending for each channel (BGR)
                        bgPixel.Item0 = (byte)(headPixel.Item0 * alpha + bgPixel.Item0 * (1 - alpha));
                        bgPixel.Item1 = (byte)(headPixel.Item1 * alpha + bgPixel.Item1 * (1 - alpha));
                        bgPixel.Item2 = (byte)(headPixel.Item2 * alpha + bgPixel.Item2 * (1 - alpha));

                        roi.Set(i, j, bgPixel);
                    }
                }
            }
            
            // Clean up
            normalizedMask.Dispose();
            roi.Dispose();
            
            if (headToCopy != head) headToCopy.Dispose();
            if (maskToCopy != alphaMask) maskToCopy.Dispose();
            
            return result;
        }

        /// <summary>
        /// Detects the head center in template image for automatic positioning
        /// </summary>
        private CvPoint? DetectTemplateHeadCenter(Mat template, FrontalFaceDetector faceDetector, ShapePredictor predictor)
        {
            try
            {
                // Save template temporarily for Dlib
                var tempPath = Path.GetTempFileName() + ".png";
                template.ImWrite(tempPath);
                
                using (var templateDlib = Dlib.LoadImage<RgbPixel>(tempPath))
                {
                    var faces = faceDetector.Operator(templateDlib);
                    
                    if (faces.Length > 0)
                    {
                        var face = faces[0];
                        // Return center of detected face
                        var centerX = (face.Left + face.Right) / 2;
                        var centerY = (face.Top + face.Bottom) / 2;
                        
                        File.Delete(tempPath);
                        return new CvPoint(centerX, centerY);
                    }
                }
                
                File.Delete(tempPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not detect face in template");
            }
            
            return null;
        }
    }
}
