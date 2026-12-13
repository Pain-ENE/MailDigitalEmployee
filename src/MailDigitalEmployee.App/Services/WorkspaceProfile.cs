using System.IO;

namespace MailDigitalEmployee.App.Services;

public static class WorkspaceProfile
{
    public static bool IsDemonstration => false;
    public static string NormalDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MailDigitalEmployee");
    public static string Directory { get; private set; } = NormalDirectory;
    internal static void SelectWorkspace(PresentationWorkspace workspace) => Directory = workspace.ActiveRoot;
    public const string TestPrefix = "【测试】";
    public const string TestListName = "邮箱助手 演示测试";
    public const string RemoteMarker = "[MailDigitalEmployee.Demonstration]";

    public static string TestTitle(string title) => title.StartsWith(TestPrefix, StringComparison.Ordinal)
        ? title : TestPrefix + title;

    public static void RequireTest(bool isTest)
    {
        // Kept for compatibility with stored test markers. All tasks use the real workspace.
    }

    public static void RequireMailAccess()
    {
        // The password gate protects the UI; background mailbox access must keep running.
    }
}
