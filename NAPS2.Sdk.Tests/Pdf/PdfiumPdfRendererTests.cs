using NAPS2.Pdf;
using NAPS2.Pdf.Pdfium;
using NAPS2.Sdk.Tests.Asserts;
using PdfSharpCore.Pdf.IO;
using Xunit;

namespace NAPS2.Sdk.Tests.Pdf;

public class PdfiumPdfRendererTests : ContextualTests
{
    [Fact]
    public void RenderPdfFromWord()
    {
        var path = CopyResourceToFile(PdfResources.word_generated_pdf, "test.pdf");

        var images = new PdfiumPdfRenderer().Render(ImageContext, path, PdfRenderSize.Default).ToList();

        Assert.Equal(2, images.Count);
        ImageAsserts.Similar(PdfResources.word_p1, images[0], ignoreResolution: true);
        ImageAsserts.Similar(PdfResources.word_p2, images[1], ignoreResolution: true);
    }

    [Fact]
    public void RenderPlainImagePdf()
    {
        var path = CopyResourceToFile(PdfResources.image_pdf, "test.pdf");

        var images = new PdfiumPdfRenderer().Render(ImageContext, path, PdfRenderSize.Default).ToList();
        
        Assert.Single(images);
        // This also verifies that the renderer gets the actual image dpi (72)
        ImageAsserts.Similar(ImageResources.dog, images[0]);
    }

    [Fact]
    public void RenderReflectedScanAtNativeSize()
    {
        lock (PdfiumNativeLibrary.Instance)
        {
            var data = PdfResources.image_pdf;
            using var doc = PdfDocument.Load(data, data.Length);
            using var page = doc.GetPage(0);
            var obj = page.GetObject(0);
            var fill = PdfMatrix.FillPage(page.BoundingBox);
            obj.Matrix = fill with { d = -fill.d, f = fill.f + fill.d };
            using var actual = PdfiumImageExtractor.GetSingleImage(ImageContext, page, true);
            Assert.NotNull(actual);
            using var expected = new PdfiumPdfRenderer().RenderPageToNewImage(
                ImageContext, page, 0, PdfRenderSize.FromDpi(72));
            ImageAsserts.Similar(expected, actual);
            Assert.Null(PdfiumImageExtractor.GetSingleImage(ImageContext, page, false));
        }
    }

    [Fact]
    public void RenderImageWithTextPdf()
    {
        var path = CopyResourceToFile(PdfResources.image_with_text_pdf, "test.pdf");

        var images = new PdfiumPdfRenderer().Render(ImageContext, path, PdfRenderSize.Default).ToList();

        Assert.Single(images);
        // This also verifies that the renderer gets the actual image dpi (72)
        ImageAsserts.Similar(ImageResources.ocr_test, images[0], ignoreResolution: true);
    }

    [Fact]
    public void RenderCmykImagePdf()
    {
        var path = CopyResourceToFile(PdfResources.image_pdf_cmyk, "test.pdf");

        var images = new PdfiumPdfRenderer().Render(ImageContext, path, PdfRenderSize.Default).ToList();

        Assert.Single(images);
        // This also verifies that the renderer gets the actual image dpi (72)
        ImageAsserts.Similar(ImageResources.dog, images[0]);
    }

    [Fact]
    public void RenderBlackAndWhiteImagePdf()
    {
        var path = CopyResourceToFile(PdfResources.image_pdf_bw, "test.pdf");

        var images = new PdfiumPdfRenderer().Render(ImageContext, path, PdfRenderSize.Default).ToList();

        Assert.Single(images);
        // This also verifies that the renderer gets the actual image dpi (72)
        ImageAsserts.Similar(ImageResources.dog_bw, images[0]);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void RenderRotatedImagePdfs(int rotation)
    {
        AssertRendersRotated(PdfResources.image_pdf, ImageResources.dog, rotation);
        AssertRendersRotated(PdfResources.image_pdf_cmyk, ImageResources.dog, rotation);
    }

    private void AssertRendersRotated(byte[] pdf, byte[] expectedImage, int rotation)
    {
        var path = CopyResourceToFile(pdf, "test.pdf");
        using (var doc = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
        {
            doc.Pages[0].Rotate = rotation;
            doc.Save(path);
        }

        var images = new PdfiumPdfRenderer().Render(ImageContext, path, PdfRenderSize.Default).ToList();

        Assert.Single(images);
        ImageAsserts.Similar(LoadImage(expectedImage).PerformTransform(new RotationTransform(rotation)), images[0]);
    }

    [Fact]
    public void RenderFormsAndAnnotations()
    {
        var path = CopyResourceToFile(PdfResources.filled_form_annotated, "test.pdf");

        var images = new PdfiumPdfRenderer().Render(ImageContext, path, PdfRenderSize.Default).ToList();

        Assert.Single(images);
        ImageAsserts.Similar(ImageResources.filled_form_annotated, images[0], ImageAsserts.XPLAT_RMSE_THRESHOLD);
    }
}