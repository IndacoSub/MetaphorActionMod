use64

; This hook replaces only the comparison. The following JNE is the game's own early exit.
cmp dword [rdx+0xA08], 0
jne resume
push rax
push r10
push r11
mov r11, @POLICY@
test dword [r11], @COMPANION_ENABLED@
jz original
@MEMBER_HIT@

mov r11, @POLICY@
test dword [r11], @COMPANION_ZERO@
jnz reject_hit
; A gauge already at zero must not enter the stun branch on a companion hit.
cmp dword [rdi+0x36E0], 0
jg original

reject_hit:
mov r11d, 1
cmp r11d, 0
pop r11
pop r10
pop rax
jmp resume

original:
pop r11
pop r10
pop rax
cmp dword [rdx+0xA08], 0

resume:
