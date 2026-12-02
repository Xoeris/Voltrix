# Ariasphere Audio FX native DSP & PipeWire bridge (based on FxSound DfxDsp, AGPL-3.0-or-later)
CC ?= cc
CXX ?= g++
AR ?= ar

VENDOR_DIR := vendor
BUILD_DIR := build
DSP_INC := -I$(VENDOR_DIR)/compat $(shell find $(VENDOR_DIR)/dsp $(VENDOR_DIR)/audiopassthru -type d | sed 's/^/-I/')
PW_CFLAGS := $(shell pkg-config --cflags libpipewire-0.3)
PW_LIBS := $(shell pkg-config --libs libpipewire-0.3)

BASE_DEFS := -DFXSOUND_LINUX=1 -DPT_NON_MFC=1 -DDSPSOFT_TARGET=1 -DPT_DSP_BUILD=PT_DSP_DFX -D_GNU_SOURCE
COMMON_FLAGS := -O2 -fPIC $(BASE_DEFS) $(DSP_INC)
CFLAGS := -std=gnu11 $(COMMON_FLAGS) -Wno-deprecated-declarations -Wno-unused-result -Wno-implicit-function-declaration
CXXFLAGS := -std=c++17 $(COMMON_FLAGS) -fpermissive -Wno-write-strings -Wno-deprecated-declarations -Wno-unused-result

C_SRCS := \
	$(VENDOR_DIR)/dsp/ptComSftDfx/Comsftwr.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Aural/Aural032/Auralp32.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Aural/Aural0/Auralp.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Dly32/Dly832/dly8p32.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Dly8/Dly8p.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Lex/Lex16/Lex16.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Lex/Lex32/Lex32.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Maximizer/Maxi16/Maxi16.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Maximizer/Maxi32/Maxi32.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Peq/Peq832/peq8p32.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Peq/Peq8/peq8p.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Play/Play16/Play16.c \
	$(VENDOR_DIR)/dsp/ptechDsp/Play/Play32/Play32.c \
	$(VENDOR_DIR)/dsp/ptechDsp/wide/Wide16/Wide16.c \
	$(VENDOR_DIR)/dsp/ptechDsp/wide/Wide32/Wide32.c

CPP_SRCS := \
	$(VENDOR_DIR)/dsp/DfxDsp.cpp \
	$(VENDOR_DIR)/dsp/DfxDspEq.cpp \
	$(VENDOR_DIR)/dsp/DfxDspPreset.cpp \
	$(VENDOR_DIR)/dsp/DfxDspPrivate.cpp \
	$(VENDOR_DIR)/dsp/DfxDspRegistry.cpp \
	$(VENDOR_DIR)/dsp/ptComSftDfx/ComsftwrCPP.cpp \
	$(VENDOR_DIR)/dsp/ptutil/COM/Com.cpp \
	$(VENDOR_DIR)/dsp/ptutil/COM/Comeprom.cpp \
	$(VENDOR_DIR)/dsp/ptutil/COM/Comget.cpp \
	$(VENDOR_DIR)/dsp/ptutil/COM/ComMem.cpp \
	$(VENDOR_DIR)/dsp/ptutil/COM/Compass.cpp \
	$(VENDOR_DIR)/dsp/ptutil/COM/Comread.cpp \
	$(VENDOR_DIR)/dsp/ptutil/COM/Comwave.cpp \
	$(VENDOR_DIR)/dsp/ptutil/COM/Comwrite.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpComm.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpEq.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpGet.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpInit.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpProcess.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpProcessClear.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpProcessInt.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpProcessReal.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpQnt.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpQuit.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpRegistryStandard.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpSession.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpSet.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpSpectrum.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxp/dfxpUniversal.cpp \
	$(VENDOR_DIR)/dsp/ptutil/dfxSharedUtil/dfxSharedUtil.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/BinauralSync/BinauralSynGet.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/BinauralSync/BinauralSynInit.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/BinauralSync/BinauralSynProcess.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/BinauralSync/BinauralSynSet.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/GraphicEq/GraphicEqGet.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/GraphicEq/GraphicEqInit.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/GraphicEq/GraphicEqInitBands.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/GraphicEq/GraphicEqInitSections.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/GraphicEq/GraphicEqProcess.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/GraphicEq/GraphicEqSet.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/spectrum/spectrumGet.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/spectrum/spectrumInit.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/spectrum/spectrumMessageValues.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/spectrum/spectrumProcess.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/spectrum/spectrumReset.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/spectrum/spectrumSet.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/SurroundSyn/SurroundSynInit.cpp \
	$(VENDOR_DIR)/dsp/ptutil/DspUtil/SurroundSyn/SurroundSynProcess.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Filt/Fil12But.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Filt/FiltbiqdSos.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Filt/FiltCalcBiqd.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Filt/FiltCalcFilterResponse.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Filt/Filtpoly.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Filt/FiltRun.cpp \
	$(VENDOR_DIR)/dsp/ptutil/PRELST/Prelst.cpp \
	$(VENDOR_DIR)/dsp/ptutil/PWAV/PwavConvert.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Qnt/Qnt.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Qnt/Qnt2But.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Qnt/QntitoBoostCut.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Qnt/Qntitol.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Qnt/Qntitor.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Qnt/Qntitor2.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Qnt/Qntrtoi.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Qnt/Qntrtol.cpp \
	$(VENDOR_DIR)/dsp/ptutil/Qnt/Qntrtor.cpp \
	$(VENDOR_DIR)/dsp/ptutil/realSample/realSampleForceLegalValues.cpp \
	$(VENDOR_DIR)/dsp/ptutil/SOS/Sos.cpp \
	$(VENDOR_DIR)/dsp/ptutil/SOS/SosGet.cpp \
	$(VENDOR_DIR)/dsp/ptutil/SOS/SosProcess.cpp \
	$(VENDOR_DIR)/dsp/ptutil/SOS/SosSet.cpp \
	$(VENDOR_DIR)/dsp/ptutil/VALS/Vals.cpp \
	$(VENDOR_DIR)/dsp/ptutil/VALS/Valscfg.cpp \
	$(VENDOR_DIR)/dsp/ptutil/VALS/Valsfile.cpp \
	$(VENDOR_DIR)/dsp/ptutil/VALS/Valsget.cpp \
	$(VENDOR_DIR)/dsp/ptutil/VALS/Valsset.cpp \
	$(VENDOR_DIR)/dsp/ptutil/VALS/Valswarp.cpp \
	$(VENDOR_DIR)/audiopassthru/src/SLOUT/Slout.cpp \
	$(VENDOR_DIR)/audiopassthru/src/MTH/Mthfreq.cpp \
	$(VENDOR_DIR)/audiopassthru/src/MTH/MthBuffer.cpp \
	$(VENDOR_DIR)/compat/reg_linux.cpp \
	$(VENDOR_DIR)/compat/support_linux.cpp

C_OBJS := $(patsubst $(VENDOR_DIR)/%.c,$(BUILD_DIR)/obj/%.o,$(C_SRCS))
CPP_OBJS := $(patsubst $(VENDOR_DIR)/%.cpp,$(BUILD_DIR)/obj/%.o,$(CPP_SRCS))
LIB_DSP := $(BUILD_DIR)/libariasphere_dsp.a

.PHONY: all clean test

all: $(BUILD_DIR)/voltrix-ariasphere $(BUILD_DIR)/ariasphere-dsp-smoke

$(BUILD_DIR)/obj/%.o: $(VENDOR_DIR)/%.c
	@mkdir -p $(dir $@)
	$(CC) $(CFLAGS) -c $< -o $@

$(BUILD_DIR)/obj/%.o: $(VENDOR_DIR)/%.cpp
	@mkdir -p $(dir $@)
	$(CXX) $(CXXFLAGS) -c $< -o $@

$(LIB_DSP): $(C_OBJS) $(CPP_OBJS)
	@mkdir -p $(dir $@)
	$(AR) rcs $@ $^

$(BUILD_DIR)/voltrix-ariasphere: ariasphere_pipewire.cpp $(LIB_DSP)
	@mkdir -p $(dir $@)
	$(CXX) -std=c++17 -O2 -I$(VENDOR_DIR)/dsp/include $(PW_CFLAGS) $< $(LIB_DSP) $(PW_LIBS) -lm -lpthread -ldl -o $@

$(BUILD_DIR)/ariasphere-dsp-smoke: dsp_smoke.cpp $(LIB_DSP)
	@mkdir -p $(dir $@)
	$(CXX) -std=c++17 -O2 -I$(VENDOR_DIR)/dsp/include $< $(LIB_DSP) -lm -lpthread -ldl -o $@

test: $(BUILD_DIR)/ariasphere-dsp-smoke
	./$(BUILD_DIR)/ariasphere-dsp-smoke

clean:
	rm -rf $(BUILD_DIR)
