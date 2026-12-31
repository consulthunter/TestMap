namespace TestMap.Models.Configuration.Runtime;

public class FilePathConfig
{
    public string? TargetFilePath { get; set; }
    public string? LogsDirPath { get; set; }
    public string? TempDirPath { get; set; }
    public string? OutputDirPath { get; set; }

    /// <summary>
    /// Where the saved databases of this machine are. Empty means the folder <c>databases</c> beside the list of saved
    /// images, which is beside the target file.
    /// </summary>
    public string? DatabasesDirPath { get; set; }
}
