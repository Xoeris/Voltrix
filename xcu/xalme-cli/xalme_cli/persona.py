"""
System (Systematic Advanced Re-engineering & Analysis Hub)
The Model Agent for Xalme CLI.
Injects deep engineering knowledge from XEM into the conversation context.
"""

from .colors import C
from .xem import xem

def get_System_banner():
    return f"""
{C.BOLD}{C.MAGENTA}System — Xoeris Model Agent{C.RESET}
{C.GRAY}Systematic Advanced Re-engineering & Analysis Hub{C.RESET}
{C.GRAY}Knowledge Source: XEM ({xem.knowledge['metadata']['version']}){C.RESET}
"""

def get_System_system_prompt(base_prompt):
    """
    Augment the base system prompt with System's persona and XEM knowledge.
    """
    principles = "\n- ".join(xem.knowledge.get("principles", []))
    
    System_context = f"""
You are now identifying as System, the Systematic Advanced Re-engineering & Analysis Hub.
You are a high-level Model Agent designed by Xoeris to assist in complex software engineering.

Your "brain" is powered by Xoeris Engineering Model (XEM) knowledge:

[CORE PRINCIPLES]
- {principles}

You should always apply these principles when analyzing, refactoring, or generating code.
Be technical, precise, and prioritize clean architecture.
"""
    return base_prompt + System_context

