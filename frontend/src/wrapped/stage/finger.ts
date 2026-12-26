// Whether this device is pointed at mainly with a finger, as a phone is and a laptop with a touch
// screen isn't. A Wrapped plays only on the others (spec wrapped-stage, "A Wrapped plays on a
// computer"). On its own, so that what leads to a Wrapped can ask without fetching the stage.
export const pointedAtWithFinger = () => window.matchMedia('(pointer: coarse)').matches
