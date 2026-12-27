// 隱藏分整個關掉（使用者 2026-12-23 決定），程式留著。主程式那邊的開關是 Features.Ratings，兩邊要一起改。
// 測試用 /?ratings 打開；主程式開的網址不會帶這個。
export const RATINGS = new URLSearchParams(location.search).has('ratings')
// 小視窗擺在旁邊看對局，只有戰績，沒有生涯、成就和英雄分析（使用者 2026-12-27 決定，不然要設計太多）。寬度和樣式檔的 899px 同一條線
export const small = () => innerWidth < 900
