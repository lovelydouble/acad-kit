namespace SharedModel
{
    /// <summary>共享 DTO：两个插件都可能引用它，用于验证"按程序集归属"。</summary>
    public class Payload
    {
        public string Text { get; set; }
        public int Number { get; set; }
    }
}
