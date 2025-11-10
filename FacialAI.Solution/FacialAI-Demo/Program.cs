using FacialAI_Demo.Services;
using Microsoft.Extensions.FileProviders;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// إضافة الخدمات
builder.Services.AddControllers();
builder.Services.AddScoped<FaceSwapService>();

var app = builder.Build();

// تفعيل استخدام الملفات الثابتة (HTML, CSS, JS, Images) مع UTF-8
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        if (ctx.File.Name.EndsWith(".html") || ctx.File.Name.EndsWith(".htm"))
        {
            ctx.Context.Response.Headers.Append("Content-Type", "text/html; charset=utf-8");
        }
    }
});
app.UseDefaultFiles();

// تفعيل الـ API Controllers
app.MapControllers();

// توجيه الصفحة الرئيسية
app.MapFallbackToFile("index.html");

app.Run();
