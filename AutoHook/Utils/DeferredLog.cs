using System.Collections.Generic;

namespace AutoHook.Utils;

/// <summary>
/// 鎖內只排、鎖外才送的 Information 行（量測記錄器共用）。
/// <see cref="Service.PrintInfo"/> 會先推進 <c>Service</c> 自己的環形緩衝區（另一把鎖）再寫 <c>PluginLog</c>（落地成檔案）——
/// 巢狀鎖加檔案 I/O，都不該在持有呼叫端的鎖時做。
/// </summary>
internal static class DeferredLog
{
    /// <summary>把一行排進佇列，**不送出**。</summary>
    public static void QueueLine(ref List<string>? pending, string line)
        => (pending ??= new List<string>()).Add(line);

    /// <summary>送出 <see cref="QueueLine"/> 排好的訊息。**必須在鎖外呼叫。**</summary>
    public static void EmitQueued(List<string>? pending)
    {
        if (pending is null)
            return;

        foreach (var line in pending)
            Service.PrintInfo(line);
    }
}
