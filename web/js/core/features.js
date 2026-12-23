// 隱藏分整個關掉（使用者 2026-12-23 決定），程式留著。主程式那邊的開關是 Features.Ratings，兩邊要一起改。
// 測試用 /?ratings 打開；主程式開的網址不會帶這個。
export const RATINGS = new URLSearchParams(location.search).has('ratings')
