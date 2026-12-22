use64

pushfq
push rax
mov rax, @VISUAL_POLICY@
cmp dword [rax], 0
je restore_registers
push rcx
push rdx
push r8
push r9
push r10
push r11

; The evaluator's RSP is 16-byte aligned, as it is at its native calls.
; Reserve the Windows x64 shadow area, the fifth argument and the live XMM registers.
sub rsp, 0x90
movdqu [rsp+0x30], xmm0
movdqu [rsp+0x40], xmm1
movdqu [rsp+0x50], xmm2
movdqu [rsp+0x60], xmm3
movdqu [rsp+0x70], xmm4
movdqu [rsp+0x80], xmm5

lea rcx, [rdi+0xC0]
lea rdx, [r14+0x10]
mov r8, [rbp+0x30]
; Pack the original opacity word and the cell index from the evaluator's frame.
movzx r9d, word [rsp+0x104]
shl r9d, 16
mov r9w, [rsp+0xF4]
mov rax, [rbp+0x10]
movzx eax, word [rax+8]
mov [rsp+0x20], eax
mov rax, @VISUAL_CALLBACK@
call rax
mov [rsp+0xF4], ax

movdqu xmm0, [rsp+0x30]
movdqu xmm1, [rsp+0x40]
movdqu xmm2, [rsp+0x50]
movdqu xmm3, [rsp+0x60]
movdqu xmm4, [rsp+0x70]
movdqu xmm5, [rsp+0x80]
add rsp, 0x90
pop r11
pop r10
pop r9
pop r8
pop rdx
pop rcx

restore_registers:
pop rax
popfq
