import type { PhenologyRow } from '@/api/types'

/** 数字为指定月份（1~12）。 */
export type MatrixSort = 'total' | 'peak' | number

function peak(row: PhenologyRow): number {
  return row.counts.indexOf(Math.max(...row.counts))
}

/** 屏幕与 PNG 共用同一份完整顺序，虚拟滚动只裁剪显示。 */
export function sortedMatrixRows(rows: PhenologyRow[], sort: MatrixSort): PhenologyRow[] {
  if (sort === 'total') return rows
  return [...rows].sort((a, b) => {
    const primary = sort === 'peak' ? peak(a) - peak(b) : b.counts[sort - 1] - a.counts[sort - 1]
    return primary || b.total - a.total || a.taxonId.localeCompare(b.taxonId)
  })
}
