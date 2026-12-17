using SharpCompress.Common;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.Utilities;

public class SharpCompressDictionaryLimitTests
{
    [Fact]
    public void Extractor_RaisesLzma2DictionaryLimit_ForVanillaArchive()
    {
        _ = new SharpCompressExtractor();

        // Archiwum vanilli ma słownik 67108908 B, czyli ponad domyślny limit 64 MiB.
        Assert.True(DictionarySizeLimits.Lzma2 >= 67108908);
    }
}
