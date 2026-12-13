namespace VirtualPaper.Common.Runtime.PlayerWeb {
    public static class PlayerWebRuntime {
        // 普通图片、视频和 Web 共用同一宿主页面；3D 只与自身复用
        public static bool CanReuse(RuntimeType current, RuntimeType next) =>
            IsDefault(current) && IsDefault(next) || current == RuntimeType.RImage3D && next == RuntimeType.RImage3D;

        public static bool IsDefault(RuntimeType type) => type is RuntimeType.RImage or RuntimeType.RVideo or RuntimeType.RWeb;
    }

    public static class PlayingFileWeb {
        public static string PlayerWeb3D => _playerWeb3D;
        public static string PlayerWeb => _playerWeb;

        private static readonly string _playerWeb3D = Path.Combine("PLAYER_Web", "3d_depth_map.html");
        private static readonly string _playerWeb = Path.Combine("PLAYER_Web", "default.html");
    }

    [Flags]
    public enum DataConfigTab {
        None = 0,
        GeneralEffect = 1,
        GeneralInfo = 2,
        GeneralInfoEdit = 4,
    }
}
