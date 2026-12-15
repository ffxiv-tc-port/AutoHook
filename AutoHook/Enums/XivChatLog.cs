namespace AutoHook.Enums;

public static class XivChatLog
{
    // LogMessage 表的 row id（台服）。
    // ⚠️ 這些是 row id 不是 opcode，跟著資料表走；改版後若對不上，表現會是「訊息永遠不命中」
    //    而不是報錯。
    public const uint
        CantFish = 3516,

        // 「現在感覺能釣到大型／小型獵物！！！」＝ 體型**鎖定**（三驚嘆號）。
        AmbLureSuccess = 5565,
        ModLureSuccess = 5569;
}