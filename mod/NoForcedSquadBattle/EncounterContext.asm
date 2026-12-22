; The player handler already checked the attacker's field-enemy role.
pushfq
push rax
push rdx
push r10
push r11
mov r11, @POLICY@
mov r10d, [r11]
and r10d, @AMBUSH_MODE_MASK@
cmp r10d, @FORCE_SQUAD_AMBUSH@
je check_scope
cmp r10d, @BLOCK_FORCED_SQUAD@
jne original

check_scope:
mov r11, @PLAYER_VTABLE@
cmp [rdi], r11
jne leader_unverified

mov rax, 0x800000000000
mov r11, @FIELD_WORLD@
mov r11, [r11]
cmp r11, 0x10000
jb world_unverified
cmp r11, rax
jae world_unverified
test r11, 7
jnz world_unverified
test dword [r11+8], 1
jnz field_transition
mov r11, [r11+0x20]
cmp r11, 0x10000
jb world_unverified
cmp r11, rax
jae world_unverified
test r11, 7
jnz world_unverified
cmp [r11], rdi
jne leader_unverified

; Verify the attacker against the current manager's array of fldEnemy pointers.
mov rdx, [r11+0x20]
mov r11, [r11+0x18]
cmp r11, 0x10000
jb enemy_roster_unverified
cmp rdx, rax
jae enemy_roster_unverified
test r11, 7
jnz enemy_roster_unverified
sub rdx, r11
jbe enemy_roster_unverified
cmp rdx, 4096*8
ja enemy_roster_unverified
test rdx, 7
jnz enemy_roster_unverified

next_enemy:
cmp [r11], rsi
je field_attacker_verified
add r11, 8
sub rdx, 8
jnz next_enemy
mov r11, @ATTACKER_UNREGISTERED_COUNTER@
jmp record_original

leader_unverified:
mov r11, @LEADER_UNVERIFIED_COUNTER@
jmp record_original
world_unverified:
mov r11, @WORLD_UNVERIFIED_COUNTER@
jmp record_original
field_transition:
mov r11, @FIELD_TRANSITION_COUNTER@
jmp record_original
enemy_roster_unverified:
mov r11, @ENEMY_ROSTER_UNVERIFIED_COUNTER@
jmp record_original

field_attacker_verified:
