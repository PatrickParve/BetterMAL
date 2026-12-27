// The time zones Settings offers (add-time-zone-setting-and-fix-dates design.md D9).

type TimeZoneOption = { name: string; city: string }
export type TimeZoneRegion = { region: string; options: TimeZoneOption[] }

// Every time zone by region, each under its city's name. The app's own is always among them:
// browsers name some zones differently (Calcutta and Kolkata), and not every one lists UTC. Left
// out are the fixed offsets Safari lists beside the cities, whose names read backwards: Etc/GMT-2
// is two hours ahead of UTC.
export function timeZoneRegions(own: string): TimeZoneRegion[] {
  const listed = Intl.supportedValuesOf('timeZone').filter((name) => !name.startsWith('Etc/'))
  const regions = new Map<string, TimeZoneOption[]>()
  for (const name of new Set([...listed, own, 'UTC'])) {
    const { region, city } = describeZone(name)
    regions.set(region, [...(regions.get(region) ?? []), { name, city }])
  }
  return [...regions].map(([region, options]) => ({
    region,
    options: options.sort((a, b) => a.city.localeCompare(b.city, 'en')),
  }))
}

// "America/New_York" is New York, and "America/Argentina/La_Rioja" La Rioja (Argentina). A name
// that holds no city, such as UTC, stands as it is.
function describeZone(name: string): { region: string; city: string } {
  const [region, ...path] = name.replaceAll('_', ' ').split('/')
  const city = path.pop()
  if (city === undefined || region === 'Etc') return { region: 'Other', city: name }
  return { region, city: path.length > 0 ? `${city} (${path.join(', ')})` : city }
}
