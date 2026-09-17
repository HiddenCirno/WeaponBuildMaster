using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WeaponBuildMaster
{
    /// <summary>
    /// 本地化文件定义。
    ///
    /// ⚠ 这里从 `Newtonsoft.Json` 换成了 `System.Text.Json`，原因是踩到一个坑：
    ///   `BepInEx/interop/Newtonsoft.Json.dll`（2MB）**是 Il2CppInterop 生成的
    ///   代理壳，不是真正的 Newtonsoft 库** —— 它里面的 `JsonPropertyAttribute`
    ///   并不继承 `System.Attribute`，拿来做特性标注会直接编译失败：
    ///
    ///       error CS0616: "JsonPropertyAttribute"不是特性类
    ///
    ///   而 `System.Text.Json` 是 .NET 6 共享框架自带的**真库**，运行时里有
    ///   （`dotnet/System.Text.Json.dll`），可以放心用。
    ///
    ///   这一改动只涉及「读我们自己的 json 文件」，跟游戏类型无关，风险为零。
    /// </summary>
    public class LocaleData
    {
        [JsonPropertyName("Language")]
        public string Language { get; set; }

        [JsonPropertyName("Translate")]
        public Dictionary<string, string> Translate { get; set; }
    }
}
