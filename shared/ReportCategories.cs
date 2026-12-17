static class ReportCategories
{
    public static readonly string[] Inventory = ["bags", "bank", "gold"];
    public static readonly string[] Progress = ["xp", "professions", "equipment", "reputations", "quests", "travel"];
    public static readonly string[] Character = [.. Inventory, .. Progress];
    public static readonly string[] Shareable = [.. Character, "recipes", "market", "auction", "presence", "loot"];
}
