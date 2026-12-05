; The stack probe helper the AOT compiler's code calls for a stack frame bigger than a page (RhpStackProbe), which a theme DLL has
; no runtime to provide. The same routine as the NativeAOT runtime's (src/coreclr/nativeaot/Runtime/amd64/MiscStubs.asm):
; touch every page from the stack pointer down to r11, the lowest address of the frame being allocated, so that the guard page
; below the committed stack is hit one page at a time and the system grows the stack, rather than skipped by a large frame.
; In: r11 = the lowest address of the new frame. Out: rax is not preserved, r11 is.

PAGE_SIZE equ 1000h

_TEXT segment
RhpStackProbe proc public
        mov     rax, rsp
        and     rax, -PAGE_SIZE
ProbeLoop:
        sub     rax, PAGE_SIZE
        test    dword ptr [rax], eax
        cmp     rax, r11
        jg      ProbeLoop
        ret
RhpStackProbe endp
_TEXT ends

end
