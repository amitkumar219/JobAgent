using JobAgent.Infrastructure;
using Microsoft.Playwright;

namespace JobAgent.Agent;

/// <summary>Prints a page to PDF with a hidden Chrome that has no scripts and no internet access.</summary>
public class ChromePdfPrinter : IPdfPrinter
{
    public async Task<byte[]> PrintAsync(string html, CancellationToken ct = default)
    {
        try
        {
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true });
            var page = await browser.NewPageAsync(new() { JavaScriptEnabled = false, Offline = true });
            await page.SetContentAsync(html);
            return await page.PdfAsync(new() { Format = "A4", Margin = new() { Top = "18mm", Bottom = "18mm", Left = "19mm", Right = "19mm" } });
        }
        catch (PlaywrightException) { throw new UserInputException("The PDF could not be made. It needs Google Chrome on this computer."); }
    }
}
