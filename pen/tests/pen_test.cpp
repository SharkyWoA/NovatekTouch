#include "../ShengPen.hpp"
#include <array>
#include <cstdio>
#include <cstdlib>
#define CHECK(p) do { if (!(p)) { std::fprintf(stderr,"failed at %d: %s\n",__LINE__,#p); std::exit(1); } } while (0)
int main() {
    for (auto model : {nvt::StylusModel::M80p,nvt::StylusModel::P81c}) {
        sheng::ScreenPen pen(model);
        std::array<uint8_t,5417> f{};
        CHECK(!pen.read(f)); // ordinary touch must not end a pen stroke
        f[257+0x38]=0x1d;
        CHECK(!pen.read(std::span(f).first(5416)));
        auto scan=pen.read(f); CHECK(scan && !scan->in_range);
        const int base=257+0x40+36;
        auto sample=[&](int plane,int node,int v){auto i=base+plane*960+node*2; f[i]=uint8_t(v); f[i+1]=uint8_t(v>>8);};
        for(int d=-1;d<=1;++d){sample(0,(10+d)*12+4,d?700:2400);sample(1,2*60+42+d,d?700:2400);}
        scan=pen.read(f); CHECK(scan && scan->in_range);
        CHECK(scan->in_range->x>15240 && scan->in_range->x<=30479);
        CHECK(scan->in_range->y>10160 && scan->in_range->y<=20319);
        pen.reset(); f.fill(0); f[257+0x38]=0x1d;
        scan=pen.read(f); CHECK(scan && !scan->in_range);
        CHECK(!sheng::pressure(model,std::array<uint8_t,2>{5,0}));
        CHECK(!sheng::pressure(model,std::array<uint8_t,3>{2,0xff,0xff}));
        CHECK(sheng::pressure(model,std::array<uint8_t,3>{5,0,0})==0);
        CHECK(sheng::pressure(model,std::array<uint8_t,3>{5,0x23,1})==291);
        CHECK(sheng::pressure(model,std::array<uint8_t,3>{5,255,255})==(model==nvt::StylusModel::M80p?8191u:16383u));
    }
    std::puts("passed: both profiles, frame routing, synthesis, rotation and pressure");
}
