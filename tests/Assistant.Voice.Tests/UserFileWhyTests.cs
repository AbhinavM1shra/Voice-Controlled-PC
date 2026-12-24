using Assistant.Understand.Files;

namespace Assistant.Voice.Tests;

/// <summary>What the user reads when a file can't be read or written: no paths, and what to do about it.</summary>
public sealed class UserFileWhyTests
{
    [Fact]
    public void A_file_that_is_open_elsewhere_and_the_others()
    {
        var path = Path.Combine(Path.GetTempPath(), $"why-{Guid.NewGuid():N}.txt");
        try
        {
            using (new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                Assert.Equal("It is open in another program.", UserFile.Why(Assert.Throws<IOException>(() => File.ReadAllText(path))));
        }
        finally
        {
            File.Delete(path);
        }
        Assert.Equal("That file or folder is no longer there.", UserFile.Why(Assert.Throws<FileNotFoundException>(() => File.ReadAllText(path))));
        Assert.Equal("Windows doesn’t allow it there, or another program has it open.", UserFile.Why(new UnauthorizedAccessException("C:\\Users\\somebody")));
        Assert.Equal("The disk is full.", UserFile.Why(new IOException("x", unchecked((int)0x80070070))));
        Assert.Equal("Try another place.", UserFile.Why(new IOException("something about C:\\Users\\somebody")));
    }
}
