using System;
using System.IO;
using KoiCardTexTool;

Console.WriteLine("Character Card Repair | Drag PNG character cards onto CharacterRepair.exe");
bool cli = args.Length > 0 && args[0] == "--no-pause";
int failures = 0;
foreach (string path in cli ? args[1..] : args)
{
    try
    {
        string input = Path.GetFullPath(path);
        string output = Path.Combine(Path.GetDirectoryName(input),
            Path.GetFileNameWithoutExtension(input) + "_repaired.png");
        Console.WriteLine(LegacyCharacterRepair.SaveCopy(input, output)
            ? "Saved: " + output : "Skipped (total length already matches): " + input);
    }
    catch (Exception e)
    {
        failures++;
        Console.WriteLine("Failed: " + path + " | " + e.Message);
    }
}
if (!cli && !Console.IsInputRedirected)
{
    Console.WriteLine("Press Enter to close.");
    Console.ReadLine();
}
return failures == 0 ? 0 : 1;
