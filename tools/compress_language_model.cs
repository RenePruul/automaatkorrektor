// dotnet run tools/compress_language_model.cs -- language-model.bin language-model.br
using System.IO.Compression;

using var source = File.OpenRead(args[0]);
using var target = File.Create(args[1]);
using var brotli = new BrotliStream(target, new BrotliCompressionOptions { Quality = 11 });
source.CopyTo(brotli);
