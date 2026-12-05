// The sky shader with its procedural cloud roof (RoofSky). Mobile GPU compilers evaluate a uniform-gated branch that
// large anyway, so the renderer compiles the sky twice; sky-roof-off.glsl replaces this file for levels without a roof.
const bool roofLayer=true;
