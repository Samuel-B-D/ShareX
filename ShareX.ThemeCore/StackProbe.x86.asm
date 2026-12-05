; The stack probe helper the AOT compiler's code calls for a stack frame bigger than a page (RhpStackProbe), which a theme DLL has
; no runtime to provide. The same routine as the NativeAOT runtime's (src/coreclr/nativeaot/Runtime/i386/MiscStubs.asm):
; touch every page from the stack pointer down to eax, the lowest address of the frame being allocated, so that the guard page
; below the committed stack is hit one page at a time and the system grows the stack, rather than skipped by a large frame.
; In: eax = the lowest address of the new frame. Out: only esp's own value is kept (it is restored). (ARM64 has no such helper:
; its compiled code probes inline.)

.686
.model flat

PAGE_SIZE equ 1000h

.code
RhpStackProbe proc public
        push    ebp
        mov     ebp, esp
        and     esp, -PAGE_SIZE
ProbeLoop:
        sub     esp, PAGE_SIZE
        test    dword ptr [esp], eax
        cmp     esp, eax
        jg      ProbeLoop
        mov     esp, ebp
        pop     ebp
        ret
RhpStackProbe endp

end
