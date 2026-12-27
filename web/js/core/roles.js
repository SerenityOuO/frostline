// 英雄的職業。來源的標籤是 Riot 給召喚峽谷用的，放到大亂鬥很多不對：逆命、提摩算射手，索拉卡、悠咪算法師，布蘭德、齊勒斯算輔助。
// 這裡只列要改的，沒列的（包括以後的新英雄）照來源。第一個是主要的職業。
// 依據是 2026-12-25 的 16.24：台服實戰統計判斷的職業、物理和魔法傷害各占多少、多少人出坦裝、多少人拿坦克引擎這類海克斯。證據不夠的不改。
const FIXED = {
  // 打傷害的法師，不是輔助
  Mage: [1, 4, 9, 17, 61, 63, 74, 76, 99, 101, 143, 161, 163, 268, 518, 800, 910],
  // 補血、上盾的輔助，不是法師
  Support: [16, 37, 40, 117, 267, 350, 427, 888, 902],
  // 射手，不是刺客也不是法師
  Marksman: [18, 29, 42, 67, 133, 166, 202, 236, 360, 901],
  // 很少人走坦克的，或不是一套帶走人的
  Fighter: [2, 5, 11, 23, 39, 58, 59, 62, 64, 92, 114, 120, 157, 164, 233, 234, 254, 777, 799],
  // 沒在幫隊友的坦克
  Tank: [32, 57, 223],
  'Marksman Mage': [22],
  'Mage Tank': [50],
  'Fighter Mage': [77, 517, 887],
  'Fighter Mage Tank': [82, 102],
  'Fighter Tank': [240],
  'Fighter Marksman': [895],
  'Assassin Mage': [35, 84, 105, 131],
  'Support Tank': [497],
}

/** 把來源的職業換成大亂鬥裡真的在做的 */
export function fixRoles(champions) {
  for (const [roles, ids] of Object.entries(FIXED)) for (const id of ids) if (champions[id]) champions[id].roles = roles.split(' ')
  return champions
}
