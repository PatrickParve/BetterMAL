import { useState } from 'react'
import { useWrappedYears } from '../../hooks/useWrappedYears.ts'
import { todayIso } from '../../utils/appTime.ts'
import { wrappedAvailable } from '../../utils/wrapped.ts'
import { pointedAtWithFinger } from '../../wrapped/stage/finger.ts'

// Whether a page offers a Wrapped, and which year's (add-year-wrapped design.md D3). With no `year`
// it is the current one's, from 20 to 31 December (Home, the profile, my list): drawn with the page,
// and withdrawn only if the years that have a Wrapped turn out not to hold it, so a page never moves
// for it. With a `year` it is the recap's own, drawn once the years hold it. Where a finger is the
// main way of pointing no Wrapped plays, so none is offered and nothing is asked for
// (redesign-wrapped-scenes design.md D10).
export function useWrappedOffer(year?: number): { year: number; offered: boolean } {
  // The page reads today once, as it mounts.
  const [today] = useState(todayIso)
  const [onPhone] = useState(pointedAtWithFinger)
  const offeredYear = year ?? Number(today.slice(0, 4))
  const available = !onPhone && wrappedAvailable(offeredYear, today)
  const years = useWrappedYears(available)
  const listed = years ? years.some((one) => one.year === offeredYear) : year === undefined
  return { year: offeredYear, offered: available && listed }
}
