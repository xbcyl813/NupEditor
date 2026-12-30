namespace NupEditor;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        ApplicationConfiguration.Initialize();
        // 先判定并加载界面语言（系统语言 / 用户已保存选择），再构建窗体与后续处理
        L10n.Init();
        Application.Run(new Form1());
    }    
}