using LinuxSplit.Community;

namespace LinuxSplit.Desktop;

/// <summary>
/// <c>linuxsplit --community-validate &lt;folder|index.json|https URL&gt;</c> and <c>--community-hash &lt;file&gt;</c>: the
/// index tools from the developer probe, in the application, so authors and index CI need no SDK. Validation downloads
/// or reads every entry and runs it through the same checks as an install, into temporary stores only.
/// </summary>
public static class CommunityTools
{
    public static int Validate(string location)
    {
        string scratch = Path.Combine(Path.GetTempPath(), $"lxs-community-validate-{Guid.NewGuid():N}");
        try
        {
            if (Directory.Exists(location) || File.Exists(location)) location = Path.GetFullPath(location);
            var (valid, problems) = CommunityValidator.ValidateAsync(CommunitySource.Parse(location), new CommunityClient(Path.Combine(scratch, "cache")),
                Path.Combine(scratch, "stores")).GetAwaiter().GetResult();
            foreach (var problem in problems) Console.WriteLine("PROBLEM: " + problem);
            Console.WriteLine($"{valid} valid entr{(valid == 1 ? "y" : "ies")}, {problems.Count} problem(s).");
            return problems.Count == 0 && valid > 0 ? 0 : 1;
        }
        catch (CommunityException ex) { Console.Error.WriteLine(ex.Message); return 1; }
        finally { try { Directory.Delete(scratch, true); } catch (IOException) { } }
    }

    public static int Hash(string file)
    {
        if (!File.Exists(file)) { Console.Error.WriteLine("File not found: " + file); return 1; }
        byte[] bytes = File.ReadAllBytes(file);
        Console.WriteLine($"{{ \"sha256\": \"{CommunityIndex.Sha256Hex(bytes)}\", \"size\": {bytes.Length} }}");
        return 0;
    }
}
