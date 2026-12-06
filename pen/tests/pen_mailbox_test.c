// Test against actual bus transactions, including the different BF and 7B ACK paths.
#include "../../src/NvtProtocol.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#define CHECK(e) do { if (!(e)) { fprintf(stderr,"line %d: %s\n",__LINE__,#e);exit(1); } } while(0)
struct mock {
    unsigned page, used, waveform_writes, busy, fail_select, last;
    unsigned char ops[128][2];
};
static int xfer(void *ctx,const uint8_t *tx,uint8_t *rx,size_t n) {
    struct mock *m=ctx;
    if (tx[0]==0xff && !rx && n==3) {m->page=(tx[1]<<15)|(tx[2]<<7);return 0;}
    unsigned addr=m->page+(tx[0]&127);
    if (rx) {
        memset(rx,0,n);
        if(addr==0x11c478 && n==40) {rx[2]=3;rx[3]=252;return 0;}
        CHECK(addr==0x11c450 && n==3);
        if(m->last==0x7b && m->busy){--m->busy;rx[2]=0xfe;}
        return 0;
    }
    if(addr==NVT_DOZE_DELAY_ADDR) {CHECK(n==3 && tx[1]==120 && tx[2]==0);return 0;}
    CHECK(addr==0x11c450 && (tx[0]&128) && m->used<128);
    unsigned i=m->used++; m->last=tx[1];
    if(tx[1]==0xbf){CHECK(n==6 && tx[3]==0 && tx[5]==0);m->ops[i][0]=tx[2];m->ops[i][1]=tx[4];}
    else {CHECK(tx[1]==0x7b && n==3);m->ops[i][0]=tx[1];m->ops[i][1]=tx[2];++m->waveform_writes;if(m->fail_select)return -1;}
    return 0;
}
int main(void) {
    struct mock m={0};struct nvt_bus bus={&m,xfer,NULL};struct nvt_map map={0};map.event_buf=0x11c400;
    uint8_t scratch[64],rx[64];struct nvt_chip c={0};c.bus=&bus;c.map=&map;c.scratch=scratch;c.rxbuf=rx;
    struct nvt_fw_info info={0};
    CHECK(nvt_set_pen_mode(&c,(enum nvt_pen_mode)2)==NVT_ERR_PARAM && !m.used);
    CHECK(nvt_start_scanning(&c,&info)==0 && m.used==3 && m.ops[0][0]==4 && !m.ops[0][1] && !m.waveform_writes);
    for(unsigned k=1;k<=3;k+=2){
        memset(&m,0,sizeof m);m.busy=2;
        CHECK(nvt_set_pen_mode(&c,(enum nvt_pen_mode)k)==0 && (unsigned)c.pen_mode==k);
        CHECK(m.used==4 && m.ops[0][0]==4 && m.ops[0][1]==1 && m.waveform_writes==3);
        for (unsigned i=1;i<m.used;++i) CHECK(m.ops[i][0]==0x7b && m.ops[i][1]==k);
        memset(&m,0,sizeof m);
        CHECK(nvt_start_scanning(&c,&info)==0 && m.used==4);
        CHECK(m.ops[0][0]==0x19 && m.ops[1][0]==1 && m.ops[2][0]==4 && m.ops[3][0]==0x7b && m.ops[3][1]==k);
    }
    memset(&m,0,sizeof m);m.busy=20;
    CHECK(nvt_set_pen_mode(&c,NVT_PEN_M80P)==NVT_ERR_TIMEOUT && c.pen_mode==NVT_PEN_OFF);
    CHECK(m.waveform_writes==10 && m.ops[m.used-1][0]==4 && !m.ops[m.used-1][1]);
    memset(&m,0,sizeof m);m.fail_select=1;
    CHECK(nvt_set_pen_mode(&c,NVT_PEN_P81C)==NVT_ERR_BUS && c.pen_mode==NVT_PEN_OFF);
    CHECK(m.waveform_writes==1 && m.ops[m.used-1][0]==4 && !m.ops[m.used-1][1]);
    puts("passed: pen waveform selection, ACK, rollback and restoration");
}
