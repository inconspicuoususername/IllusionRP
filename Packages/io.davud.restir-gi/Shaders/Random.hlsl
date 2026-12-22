#ifndef RESTIR_GI_RANDOM_INCLUDED
#define RESTIR_GI_RANDOM_INCLUDED

// PCG: one random uint per call, seeded per pixel and frame.
struct ReSTIRGIRandom
{
    uint state;
};

ReSTIRGIRandom ReSTIRGIInitRandom(uint2 pixel, uint frame, uint stream)
{
    ReSTIRGIRandom random;
    random.state = pixel.x * 73856093u ^ pixel.y * 19349663u ^ frame * 83492791u ^ stream * 2654435761u;
    return random;
}

float ReSTIRGINextFloat(inout ReSTIRGIRandom random)
{
    random.state = random.state * 747796405u + 2891336453u;
    uint word = ((random.state >> ((random.state >> 28u) + 4u)) ^ random.state) * 277803737u;
    word = (word >> 22u) ^ word;
    return (word >> 8) * (1.0 / 16777216.0);
}

#endif