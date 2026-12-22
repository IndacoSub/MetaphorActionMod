use64
pushfq
push rax
push r10
push r11

mov r11, @POLICY@
test dword [r11], @COMPANION_ONE@
jz leader
@MEMBER_HIT@
mov eax, [rsp+0x10]
cmp eax, [rdi+0x36E0]
jne leader
; Cancel the original stun subtraction on a companion hit by adding back its operand.
add eax, edx
mov [rsp+0x10], rax
jmp original

leader:
mov rax, [rsp+0x10]
; Keep nonpositive gauges and hits that would not break the gauge as they are.
test eax, eax
jle original
cmp edx, eax
jl original
cmp edx, 0x7FFFFFFF
je original
cmp dword [rbp+0x100], 0
jle original
@LEADER_HIT@
cmp eax, [rdi+0x36E0]
jne original

; Let the original subtraction and store leave a gauge of one.
lea eax, [rdx+1]
mov [rsp+0x10], rax
original:
pop r11
pop r10
pop rax
popfq
