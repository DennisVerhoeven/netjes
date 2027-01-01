# Netjes.Images.SkiaSharp

Image processing for the [Netjes](https://www.nuget.org/packages/Netjes) `<Image>` endpoint, built on SkiaSharp (MIT). Without it the endpoint serves cached originals. With it the endpoint resizes images to the requested width, never larger than the source, and encodes them as WebP.

## Install

```bash
dotnet add package Netjes.Images.SkiaSharp --version 0.0.10
```

```csharp
builder.Services.AddNetjes();
builder.Services.AddNetjesSkiaImages();   // before or after AddNetjes()
```

Options:

```csharp
builder.Services.AddNetjesSkiaImages(o =>
{
    o.MaxPixels = 40_000_000;                    // refuse images whose header declares more (default)
    o.MaxConcurrency = Environment.ProcessorCount; // images decoded and encoded at once (default)
});
```

## What it does

- Decodes PNG, JPEG and WebP, and only bytes that start with the declared format's signature. The output is WebP when the browser accepts it. Otherwise JPEG and WebP sources keep their format and PNG stays PNG.
- Applies EXIF orientation, then cuts to the requested aspect around the source crop and focal point. An invalid crop is ignored as a whole. Without a crop, large JPEGs are decoded at a reduced size.
- Passes GIFs (animated too) and AVIFs through unchanged.
- Refuses every other format (BMP and ICO, for example), bytes that do not match their declared format, and images that fail to decode. A refused image is not passed through.
- Refuses an image whose header declares more than `MaxPixels` before decoding it, because a small file can claim a huge size.
- Answers 400 from the endpoint for a refused local file or registered public source, and 502 for a refused remote image (the remote host supplied bad bytes).
- Uses `SkiaSharp.NativeAssets.Linux.NoDependencies` on Linux, so it runs in the slim ASP.NET Core images.

## Security

This package decodes bytes that visitors and remote hosts control, with native codecs (libjpeg-turbo, libpng, libwebp and others inside SkiaSharp's Skia build). Native image codecs have a history of memory-safety vulnerabilities. Update `Netjes.Images.SkiaSharp` and watch SkiaSharp releases and advisories. The pixel limit and the concurrency cap bound resource use. They do not protect against a codec bug.

Restrict `Netjes:Images:RemoteHosts` to hosts you trust and leave `AllowSvg` off.

## Versions

Use the same version as `Netjes` (0.0.10 above). The two are released together. The [images guide](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/images.md) covers `<Image>`, the endpoint's limits and `IImageProcessor`. MIT licensed.
