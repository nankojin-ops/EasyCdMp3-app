using System.Collections.Generic;

namespace EasyCdMp3.Core
{
    public static class ErrorCatalog
    {
        private static readonly Dictionary<AppErrorCode, AppErrorInfo> Catalog = CreateCatalog();

        private static Dictionary<AppErrorCode, AppErrorInfo> CreateCatalog()
        {
            Dictionary<AppErrorCode, AppErrorInfo> map = new Dictionary<AppErrorCode, AppErrorInfo>();

            Add(map, AppErrorCode.None,
                "正常",
                "処理は正常に完了しました。",
                string.Empty);

            Add(map, AppErrorCode.Unknown,
                "エラーが発生しました",
                "予期しない問題が発生したため、処理を完了できませんでした。",
                "しばらく待ってからもう一度お試しください。改善しない場合は技術情報をご確認ください。");

            Add(map, AppErrorCode.MediaFoundationMp3Unavailable,
                "MP3変換機能が見つかりません",
                "このパソコンでは MP3 を作るための Windows 標準機能が不足しています。",
                "Windows N/KN 版をお使いの場合、「Media Feature Pack」を追加してから再起動してください。");

            Add(map, AppErrorCode.CdDriveNotFound,
                "CDドライブが見つかりません",
                "CD ドライブが見つかりませんでした。",
                "ドライブの接続を確認し、「再読み込み」を押すか「テスト用仮想 CD」でお試しください。");

            Add(map, AppErrorCode.CdNoMedia,
                "CDがセットされていません",
                "CD が入っていないか、トレイが開いています。",
                "音楽 CD をセットしてトレイを閉じ、「再読み込み」を押してください。");

            Add(map, AppErrorCode.CdDataOnly,
                "音楽トラックがありません",
                "この CD には音楽データが含まれていません。",
                "音楽 CD（オーディオ CD）を入れてお試しください。");

            Add(map, AppErrorCode.CdReadError,
                "CDを読み取れませんでした",
                "CD の読み取りに失敗しました。",
                "盤面の汚れ・傷を確認し、やわらかい布で拭いてから再試行してください。");

            Add(map, AppErrorCode.CdTocInvalid,
                "CD情報を読み取れませんでした",
                "CD の曲目情報を正しく読み取れませんでした。",
                "CD を入れ直して「再読み込み」を押してください。コピーガード付き CD には対応していません。");

            Add(map, AppErrorCode.UnsupportedInputFormat,
                "対応していないファイル形式です",
                "このファイル形式は変換できません。",
                "対応形式（WAV/FLAC/M4A/AAC/WMA/MP3/MP4）か確認してください。音声がないファイルや保護付きファイルは変換できません。");

            Add(map, AppErrorCode.DiskFull,
                "空き容量が足りません",
                "保存先の空き容量が足りません。",
                "不要なファイルを整理するか、空き容量の多いフォルダを保存先に選んでください。");

            Add(map, AppErrorCode.OutputAccessDenied,
                "保存先に書き込めません",
                "保存先フォルダに書き込む権限がありません。",
                "「ミュージック」フォルダなど、ご自身のフォルダを保存先に選んでください。");

            Add(map, AppErrorCode.OutputPathTooLong,
                "保存先の階層が深すぎます",
                "保存先フォルダの階層が深すぎるため保存できません。",
                "「ミュージック」直下など、階層の浅いフォルダを保存先に選んでください。");

            Add(map, AppErrorCode.OutputPathInvalid,
                "保存先の指定が正しくありません",
                "指定された保存先フォルダを使用できません。",
                "「参照」ボタンからパソコン内の有効なフォルダを選び直してください。");

            Add(map, AppErrorCode.OutputFileCollision,
                "ファイル名が重複しています",
                "同じ名前のファイルが多数存在するため、新しい名前で保存できませんでした。",
                "別の保存先フォルダを選ぶか、既存ファイルを整理してから再試行してください。");

            Add(map, AppErrorCode.NetworkOffline,
                "インターネットに接続できません",
                "インターネットに接続できませんでした。",
                "通信状態をご確認いただくか、曲名を手入力してそのまま取り込めます。");

            Add(map, AppErrorCode.LookupTimeout,
                "検索がタイムアウトしました",
                "検索に時間がかかりすぎました。",
                "しばらく待ってからもう一度お試しください。手入力で続行できます。");

            Add(map, AppErrorCode.LookupRateLimited,
                "検索サービスが混雑しています",
                "検索サービスが混み合っています。",
                "数秒待ってからもう一度お試しください。手入力で続行することもできます。");

            Add(map, AppErrorCode.LookupHostRejected,
                "安全でない接続先を中止しました",
                "安全でない接続先のため通信を中止しました。",
                "接続エラーが発生したため、手動入力で続行してください。");

            Add(map, AppErrorCode.LookupFailed,
                "曲情報の取得に失敗しました",
                "オンライン検索から曲情報を取得できませんでした。",
                "しばらく待ってから再試行するか、曲名を手入力してそのまま取り込めます。");

            Add(map, AppErrorCode.LookupNotFound,
                "曲情報が見つかりませんでした",
                "一致する CD・アルバム情報が見つかりませんでした。",
                "検索キーワードを変えて再試行するか、曲名を手入力してください。");

            Add(map, AppErrorCode.InvalidDiscId,
                "CD識別子を確認できません",
                "CD の識別情報を正しく作成できなかったため、オンライン検索できませんでした。",
                "キーワード検索をお試しいただくか、曲名を手入力して続行してください。");

            Add(map, AppErrorCode.InvalidCoverImage,
                "ジャケット画像を使用できません",
                "ジャケット画像の形式またはサイズが非対応です。",
                "5 MB 以下・4096×4096 ピクセル以下の JPEG / PNG 画像をご利用ください。");

            Add(map, AppErrorCode.InvalidId3Tag,
                "曲情報の読み込みをスキップしました",
                "ファイル内の既存曲情報（タグ）の形式を正しく読み取れませんでした。",
                "曲名を手動で確認して続行してください。");

            Add(map, AppErrorCode.InvalidJson,
                "検索応答を解析できませんでした",
                "受け取ったデータ形式が正しくないため読み込めませんでした。",
                "しばらく待ってから再試行するか、手動入力で続行してください。");

            Add(map, AppErrorCode.SettingsCorrupted,
                "初期設定で起動しました",
                "前回の設定を読み込めなかったため初期設定で起動しました。",
                "そのまま問題なくご利用いただけます（次回終了時に保存し直します）。");

            Add(map, AppErrorCode.NoTracksSelected,
                "曲が選ばれていません",
                "取り込む曲が選択されていません。",
                "チェックボックスで取り込みたい曲を 1 曲以上選んでください。");

            Add(map, AppErrorCode.InputFileNotFound,
                "ファイルが見つかりません",
                "指定されたファイルまたはフォルダが見つかりませんでした。",
                "ファイルが移動・削除されていないか確認し、一覧に追加し直してください。");

            Add(map, AppErrorCode.Cancelled,
                "処理を中止しました",
                "処理を中止しました。",
                "途中のファイルは自動的に削除しました。");

            Add(map, AppErrorCode.DrmProtectedOrUnreadable,
                "保護付きまたは読み込み不能なファイルです",
                "コピー保護されているか、破損しているため変換できません。",
                "保護のない通常の音声ファイルをご指定ください。");

            return map;
        }

        private static void Add(
            Dictionary<AppErrorCode, AppErrorInfo> map,
            AppErrorCode code,
            string title,
            string message,
            string guidance)
        {
            map[code] = new AppErrorInfo(code, title, message, guidance);
        }

        public static AppErrorInfo Get(AppErrorCode code)
        {
            AppErrorInfo info;
            if (Catalog.TryGetValue(code, out info))
            {
                return info;
            }
            return Catalog[AppErrorCode.Unknown];
        }

        public static string FormatUserMessage(AppErrorCode code)
        {
            AppErrorInfo info = Get(code);
            if (string.IsNullOrEmpty(info.Guidance))
            {
                return info.Message;
            }
            return info.Message + "\n" + info.Guidance;
        }
    }
}
