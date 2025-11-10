using Microsoft.AspNetCore.Mvc;
using FacialAI_Demo.Services;
using CvPoint = OpenCvSharp.Point;

namespace FacialAI_Demo.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class FaceSwapController : ControllerBase
    {
        private readonly FaceSwapService _faceSwapService;
        private readonly ILogger<FaceSwapController> _logger;

        public FaceSwapController(FaceSwapService faceSwapService, ILogger<FaceSwapController> logger)
        {
            _faceSwapService = faceSwapService;
            _logger = logger;
        }

        [HttpPost("swap")]
        public async Task<IActionResult> SwapFace(
            [FromForm] IFormFile childImage, 
            [FromForm] IFormFile templateImage, 
            [FromForm] int? centerX = null, 
            [FromForm] int? centerY = null,
            [FromForm] double? headScale = null,
            [FromForm] bool? useSeamlessClone = null)
        {
            try
            {
                if (childImage == null || childImage.Length == 0)
                {
                    return BadRequest(new { errorCode = "NO_CHILD_IMAGE", message = "Child image is required" });
                }

                if (templateImage == null || templateImage.Length == 0)
                {
                    return BadRequest(new { errorCode = "NO_TEMPLATE_IMAGE", message = "Template image is required" });
                }

                // Read images
                byte[] childImageBytes;
                byte[] templateImageBytes;

                using (var ms = new MemoryStream())
                {
                    await childImage.CopyToAsync(ms);
                    childImageBytes = ms.ToArray();
                }

                using (var ms = new MemoryStream())
                {
                    await templateImage.CopyToAsync(ms);
                    templateImageBytes = ms.ToArray();
                }

                // Set center point if provided
                CvPoint? centerPoint = null;
                if (centerX.HasValue && centerY.HasValue)
                {
                    centerPoint = new CvPoint(centerX.Value, centerY.Value);
                }

                // Set head scale (default 1.0)
                var scale = headScale ?? 1.0;
                if (scale < 0.3 || scale > 3.0)
                {
                    scale = 1.0; // Reset to default if out of range
                }

                // Use seamless clone by default (true gives best results)
                var seamlessClone = useSeamlessClone ?? true;

                _logger.LogInformation($"Processing face swap with scale={scale}, seamlessClone={seamlessClone}");

                // Perform face swap
                var resultBytes = await _faceSwapService.SwapFaceAsync(
                    childImageBytes, 
                    templateImageBytes, 
                    centerPoint, 
                    scale, 
                    seamlessClone);

                if (resultBytes == null)
                {
                    return BadRequest(new { errorCode = "FACE_SWAP_FAILED", message = "Face swap processing failed. Please ensure a clear face is visible in the image." });
                }

                // Return result image
                return File(resultBytes, "image/png", "result.png");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing face swap request");
                return StatusCode(500, new { errorCode = "SERVER_ERROR", message = "An error occurred while processing your request" });
            }
        }

        [HttpGet("info")]
        public IActionResult GetInfo()
        {
            return Ok(new
            {
                version = "2.0",
                features = new[]
                {
                    "Seamless Clone (Poisson Blending) for professional color matching",
                    "GrabCut for precise head segmentation",
                    "Soft-edge alpha masks for smooth blending",
                    "Automatic face detection and positioning",
                    "Configurable head scaling"
                },
                parameters = new
                {
                    childImage = "The image containing the head to extract",
                    templateImage = "The template/body image to apply the head to",
                    centerX = "(Optional) X coordinate for head placement",
                    centerY = "(Optional) Y coordinate for head placement",
                    headScale = "(Optional) Scale factor for head size (0.3-3.0, default 1.0)",
                    useSeamlessClone = "(Optional) Use Poisson blending for best results (default true)"
                }
            });
        }
    }
}
